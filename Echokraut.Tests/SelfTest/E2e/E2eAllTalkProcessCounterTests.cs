using System;
using Echokraut.Services;
using Echokraut.Services.SelfTest.E2e;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

public class E2eAllTalkProcessCounterTests
{
    private const string Stub = @"E:\EkE2E\alltalk_tts";
    private const string Installer = @"E:\EkE2E\EchokrautLocalInstaller";
    private static readonly DateTime T0 = new(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);

    private static SystemProcess P(int id, int parent, string? image, string? cmd = null) => new(id, parent, T0, image, cmd);

    [Fact]
    public void Count_StubPythonCmdAndInstaller_AreEachCounted()
    {
        var processes = new[]
        {
            P(10, 1, Installer + @"\EchokrautLocalInstaller.exe"),
            P(11, 10, @"C:\Windows\System32\cmd.exe"),
            P(12, 11, @"E:\EkE2E\echokrautts\.venv\Scripts\python.exe", @"python -u E:\EkE2E\alltalk_tts\script.py"),
        };

        var result = E2eAllTalkProcessCounter.Count(processes, Stub, Installer);

        Assert.Equal(new E2eAllTalkProcesses(2, 1), result);
    }

    [Fact]
    public void Count_NothingOfTheStub_IsZero()
    {
        var processes = new[]
        {
            P(20, 1, @"C:\Windows\System32\cmd.exe"),
            P(21, 1, @"E:\EkE2E\echokrautts\.venv\Scripts\python.exe", @"python -m server --port 8765"),
            P(22, 1, @"E:\Other\EchokrautLocalInstaller\EchokrautLocalInstaller.exe"),
            P(23, 1, null),
        };

        var result = E2eAllTalkProcessCounter.Count(processes, Stub, Installer);

        Assert.Equal(new E2eAllTalkProcesses(0, 0), result);
    }

    [Fact]
    public void Count_InstallerFolderPrefixOfAnotherFolder_IsNotAnInstaller()
    {
        var processes = new[] { P(30, 1, @"E:\EkE2E\EchokrautLocalInstallerOld\EchokrautLocalInstaller.exe") };

        Assert.Equal(new E2eAllTalkProcesses(0, 0), E2eAllTalkProcessCounter.Count(processes, Stub, Installer));
    }

    [Fact]
    public void Count_MatchesStubFolderCaseInsensitive()
    {
        var processes = new[] { P(40, 1, @"x\python.exe", @"python -u e:\eke2e\ALLTALK_TTS\script.py") };

        Assert.Equal(new E2eAllTalkProcesses(1, 0), E2eAllTalkProcessCounter.Count(processes, Stub, Installer));
    }
}
