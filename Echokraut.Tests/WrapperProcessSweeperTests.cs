using System;
using System.Collections.Generic;
using System.Linq;
using Echokraut.DataClasses;
using Echokraut.Services;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Echotools.Logging.Services;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace Echokraut.Tests;

public class WrapperProcessSweeperTests
{
    private const string Root = @"E:\EkE2E";
    private const int Game = 100;
    private static readonly DateTime T0 = new(2026, 12, 4, 19, 0, 0, DateTimeKind.Utc);
    private static readonly IReadOnlyList<string> Folders = WrapperProcessSweeper.OwnedFolders(Root)!;

    private static SystemProcess P(int id, int parent, int minute, string? image, string? commandLine = null) =>
        new(id, parent, T0.AddMinutes(minute), image, commandLine);

    // The orphan of run 20261204-195410: uv -> venv launcher -> bootstrap interpreter (uv python folder) -> server.
    private static readonly SystemProcess Launcher = P(1, 0, -60, @"C:\Windows\explorer.exe");
    private static readonly SystemProcess GameProcess = P(Game, 1, -30, @"C:\Games\ffxiv_dx11.exe");
    private static readonly SystemProcess Uv = P(200, 199, 1, @"E:\EkE2E\echokrautts\.uv\uv.exe", @"uv run python E:\EkE2E\echokrautts\bootstrap\bootstrap.py");
    private static readonly SystemProcess VenvLauncher = P(201, 200, 2, @"E:\EkE2E\echokrautts\.venv\Scripts\python.exe");
    private static readonly SystemProcess Bootstrap = P(202, 201, 3, @"C:\Users\x\AppData\Roaming\uv\python\cpython-3.11\python.exe",
        @"python.exe E:\EkE2E\echokrautts\bootstrap\bootstrap.py --port 8765");
    private static readonly SystemProcess Server = P(203, 202, 4, @"C:\Users\x\AppData\Roaming\uv\python\cpython-3.11\python.exe", "-m src.omnivoice_backend");

    private static List<int> Selected(params SystemProcess[] processes) =>
        WrapperProcessSweeper.Select(processes, Folders, Game).Select(p => p.Id).ToList();

    [Fact]
    public void Select_TheWholeWrapperTree_IncludingInterpretersOutsideTheRoot()
    {
        Assert.Equal(new[] { 200, 201, 202, 203 }, Selected(Launcher, GameProcess, Uv, VenvLauncher, Bootstrap, Server));
    }

    [Fact]
    public void Select_PythonOnlyByItsCommandLine_AndItsChildren()
    {
        Assert.Equal(new[] { 202, 203 }, Selected(Launcher, GameProcess, Bootstrap, Server));
    }

    [Fact]
    public void Select_InstallerOfThisRoot()
    {
        var installer = P(300, Game, 0, @"E:\EkE2E\EchokrautLocalInstaller\EchokrautLocalInstaller.exe");
        Assert.Equal(new[] { 300 }, Selected(Launcher, GameProcess, installer));
    }

    [Fact]
    public void Select_NeverOtherRootsPrefixTwinsOrNonInterpretersNamingTheRoot()
    {
        var otherRoot = P(400, 1, 0, @"G:\LocalTTS\echokrautts\.uv\uv.exe");
        var prefixTwin = P(401, 1, 0, @"E:\EkE2E2\echokrautts\.uv\uv.exe");
        var editor = P(402, 1, 0, @"C:\Windows\notepad.exe", @"notepad.exe E:\EkE2E\echokrautts\config.json");
        var otherInstaller = P(403, 1, 0, @"G:\LocalTTS\EchokrautLocalInstaller\EchokrautLocalInstaller.exe");

        Assert.Empty(Selected(Launcher, GameProcess, otherRoot, prefixTwin, editor, otherInstaller));
    }

    [Fact]
    public void Select_NeverTheGameOrItsAncestors_EvenWhenTheyRunFromTheRoot()
    {
        var oddLauncher = P(50, 0, -90, @"E:\EkE2E\EchokrautLocalInstaller\launcher.exe");
        var game = P(Game, 50, -30, @"C:\Games\ffxiv_dx11.exe");

        Assert.Empty(Selected(oddLauncher, game));
    }

    [Fact]
    public void Select_SkipsAChildOlderThanItsParent_ThatSitsOnAReusedId()
    {
        var stranger = P(210, 200, -10, @"C:\Windows\System32\svchost.exe");

        Assert.Equal(new[] { 200 }, Selected(Launcher, GameProcess, Uv, stranger));
    }

    [Fact]
    public void Select_NeverTheDeveloperTestVenv()
    {
        var testVenv = P(500, 1, 0, @"E:\EkE2E\echokrautts\.venv-test\Scripts\python.exe");
        var testRun = P(501, 1, 0, @"C:\Users\x\AppData\Roaming\uv\python\cpython-3.11\python.exe",
            @"python.exe -m pytest E:\EkE2E\echokrautts\.venv-test");

        Assert.Empty(Selected(Launcher, GameProcess, testVenv, testRun));
    }

    [Theory]
    [InlineData(@"E:\EkE2E", @"E:\EkE2E\echokrautts\")]
    [InlineData(@"E:\EkE2E\", @"E:\EkE2E\echokrautts\")]
    [InlineData(@"E:\", @"E:\echokrautts\")]
    [InlineData(@"\\server\share\tts", @"\\server\share\tts\echokrautts\")]
    public void OwnedFolders_AbsoluteRoots(string root, string expectedWrapperFolder)
    {
        Assert.Equal(expectedWrapperFolder, WrapperProcessSweeper.OwnedFolders(root)![0]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData(@"LocalTTS")]
    [InlineData(@"\LocalTTS")]
    public void OwnedFolders_UnusableRoot_IsNull(string? root)
    {
        Assert.Null(WrapperProcessSweeper.OwnedFolders(root));
    }

    private sealed class FakeTable(params SystemProcess[] processes) : ISystemProcessTable
    {
        public readonly List<int> Killed = [];
        public readonly HashSet<int> KillThrows = [];
        public readonly HashSet<int> Survives = [];
        public readonly List<TimeSpan> Waits = [];
        public IReadOnlyList<SystemProcess> Snapshot() => processes;

        public void Kill(SystemProcess p)
        {
            if (KillThrows.Contains(p.Id)) throw new UnauthorizedAccessException("denied");
            Killed.Add(p.Id);
        }

        public readonly HashSet<int> WaitThrows = [];

        public bool WaitForExit(SystemProcess p, TimeSpan timeout)
        {
            if (WaitThrows.Contains(p.Id)) throw new System.ComponentModel.Win32Exception(5, "denied");
            Waits.Add(timeout);
            return !Survives.Contains(p.Id) && !KillThrows.Contains(p.Id);
        }
    }

    private readonly Mock<ILogService> _log = new();
    private static readonly EKEventId Ev = new(0, TextSource.Backend);

    [Fact]
    public void Sweep_KillsEverySelectedProcess_EvenWhenOneKillThrows()
    {
        var table = new FakeTable(Launcher, GameProcess, Uv, VenvLauncher, Bootstrap);
        table.KillThrows.Add(201);

        var allGone = new WrapperProcessSweeper(_log.Object, table, Game, new FakeTimeProvider(T0)).Sweep(Root, TimeSpan.FromSeconds(1), Ev);

        Assert.False(allGone);
        Assert.Equal(new[] { 200, 202 }, table.Killed);
        _log.Verify(l => l.Warning(It.IsAny<string>(), "Could not end pid 201: denied", It.IsAny<EchoEventId>()), Times.Once);
    }

    [Fact]
    public void Sweep_AWaitThatThrows_IsFalse_AndStillWaitsForTheRest()
    {
        var table = new FakeTable(Launcher, GameProcess, Uv, VenvLauncher);
        table.WaitThrows.Add(200);

        var allGone = new WrapperProcessSweeper(_log.Object, table, Game, new FakeTimeProvider(T0)).Sweep(Root, TimeSpan.FromSeconds(1), Ev);

        Assert.False(allGone);
        Assert.Single(table.Waits);
        _log.Verify(l => l.Warning(It.IsAny<string>(), "Could not wait for pid 200: denied", It.IsAny<EchoEventId>()), Times.Once);
    }

    [Fact]
    public void Select_UvOnlyByItsCommandLine()
    {
        var sharedUv = P(600, 1, 0, @"C:\Tools\uv\uv.exe", @"uv run --project E:\EkE2E\echokrautts\ python bootstrap.py");

        Assert.Equal(new[] { 600 }, Selected(Launcher, GameProcess, sharedUv));
    }

    [Fact]
    public void Sweep_NothingOfTheInstallRuns_IsTrue_WithoutKilling()
    {
        var table = new FakeTable(Launcher, GameProcess);

        Assert.True(new WrapperProcessSweeper(_log.Object, table, Game).Sweep(Root, TimeSpan.FromSeconds(1), Ev));
        Assert.Empty(table.Killed);
    }

    [Fact]
    public void Sweep_AProcessThatOutlivesTheBudget_IsFalse()
    {
        var table = new FakeTable(Launcher, GameProcess, Uv);
        table.Survives.Add(200);

        Assert.False(new WrapperProcessSweeper(_log.Object, table, Game, new FakeTimeProvider(T0)).Sweep(Root, TimeSpan.FromSeconds(1), Ev));
        Assert.Equal(new[] { TimeSpan.FromSeconds(1) }, table.Waits);
    }

    [Fact]
    public void Sweep_RelativeRoot_RefusesWithAWarning()
    {
        var table = new FakeTable(Launcher, GameProcess, Uv);

        Assert.False(new WrapperProcessSweeper(_log.Object, table, Game).Sweep("LocalTTS", TimeSpan.FromSeconds(1), Ev));
        Assert.Empty(table.Killed);
        _log.Verify(l => l.Warning(It.IsAny<string>(), "Not sweeping: install root 'LocalTTS' is not an absolute path.", It.IsAny<EchoEventId>()), Times.Once);
    }

    [Fact]
    public void Sweep_WithoutAProcessTable_DoesNothing()
    {
        Assert.True(new WrapperProcessSweeper(_log.Object, null, Game).Sweep(Root, TimeSpan.FromSeconds(1), Ev));
    }
}
