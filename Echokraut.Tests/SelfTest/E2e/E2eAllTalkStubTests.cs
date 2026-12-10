using System;
using System.IO;
using Echokraut.Helper.Functional;
using Echokraut.Services.SelfTest.E2e;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

public sealed class E2eAllTalkStubTests : IDisposable
{
    private readonly string _root = Path.Join(Path.GetTempPath(), "ekstub-" + Guid.NewGuid().ToString("N"));
    private string Folder => Path.Join(_root, TtsPaths.AllTalkFolder);

    public E2eAllTalkStubTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void Write_CreatesMarkerCondaBatEnvAndScript_WithPortAndPythonDir()
    {
        var python = Path.Join(_root, "echokrautts", ".venv", "Scripts");

        Assert.Null(E2eAllTalkStub.Write(_root, 7861, python));

        Assert.True(File.Exists(Path.Join(Folder, E2eAllTalkStub.MarkerFile)));
        var bat = File.ReadAllText(Path.Join(Folder, "alltalk_environment", "conda", "condabin", "conda.bat"));
        Assert.Contains($"set \"PATH={python};%PATH%\"", bat);
        var env = Path.Join(Folder, "alltalk_environment", "env");
        Assert.True(Directory.Exists(env));
        Assert.Empty(Directory.GetFileSystemEntries(env));
        var script = File.ReadAllText(Path.Join(Folder, "script.py"));
        Assert.Contains("(\"127.0.0.1\", 7861)", script);
        Assert.Contains("print(\"Server Ready\", flush=True)", script);
        Assert.Contains("\"/api/ready\"", script);
    }

    [Fact]
    public void Script_AnswersOnlyApiReady_NeverApiVoices()
    {
        var script = E2eAllTalkStub.Script(7851);
        Assert.DoesNotContain("/api/voices", script);
        Assert.Contains("self.send_error(404)", script);
        Assert.Contains("b\"Ready\"", script);
    }

    [Fact]
    public void Write_FolderWithoutMarker_IsRefused_AndLeftUntouched()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Join(Folder, "script.py"), "real alltalk");

        var refused = E2eAllTalkStub.Write(_root, 7851, "py");

        Assert.Equal($"{Folder} exists without {E2eAllTalkStub.MarkerFile} (a real AllTalk install?), not touched", refused);
        Assert.Equal("real alltalk", File.ReadAllText(Path.Join(Folder, "script.py")));
        Assert.False(File.Exists(Path.Join(Folder, E2eAllTalkStub.MarkerFile)));
    }

    [Fact]
    public void Write_OverALeftoverStub_RewritesIt()
    {
        Assert.Null(E2eAllTalkStub.Write(_root, 7000, "py"));
        Assert.Null(E2eAllTalkStub.Write(_root, 7001, "py"));
        Assert.Contains("(\"127.0.0.1\", 7001)", File.ReadAllText(Path.Join(Folder, "script.py")));
    }

    [Fact]
    public void Remove_WithMarker_DeletesTheFolder()
    {
        E2eAllTalkStub.Write(_root, 7851, "py");
        Directory.CreateDirectory(Path.Join(Folder, "voices"));
        File.WriteAllText(Path.Join(Folder, "voices", "a.wav"), "x");

        Assert.Equal(E2eAllTalkStub.Removal.Removed, E2eAllTalkStub.Remove(_root));
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public void Remove_WithoutMarker_IsRefused_AndKeepsTheFolder()
    {
        Directory.CreateDirectory(Folder);
        Assert.Equal(E2eAllTalkStub.Removal.RefusedNoMarker, E2eAllTalkStub.Remove(_root));
        Assert.True(Directory.Exists(Folder));
    }

    [Fact]
    public void Remove_NoFolder_IsAbsent() =>
        Assert.Equal(E2eAllTalkStub.Removal.Absent, E2eAllTalkStub.Remove(_root));

    [Fact]
    public void RemoveReadyFile_DeletesAStaleReadyTxtNextToTheInstaller()
    {
        var ready = E2eAllTalkStub.ReadyFile(_root);
        Assert.Equal(Path.Join(_root, "EchokrautLocalInstaller", "Ready.txt"), ready);
        Directory.CreateDirectory(Path.GetDirectoryName(ready)!);
        File.WriteAllText(ready, " ");

        Assert.True(E2eAllTalkStub.RemoveReadyFile(_root));
        Assert.False(File.Exists(ready));
        Assert.False(E2eAllTalkStub.RemoveReadyFile(_root));
    }

    [Fact]
    public void FindPython_NoVenv_IsNull() => Assert.Null(E2eAllTalkStub.FindPython(_root));

    [Fact]
    public void FindPython_TakesTheFirstVenvThatHasPythonExe()
    {
        Directory.CreateDirectory(Path.Join(_root, "echokrautts", ".venv", "Scripts"));
        var second = Path.Join(_root, "echokrautts", ".venv-moss", "Scripts");
        var third = Path.Join(_root, "echokrautts", ".venv-xtts", "Scripts");
        foreach (var dir in new[] { second, third })
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Join(dir, "python.exe"), "");
        }

        Assert.Equal(second, E2eAllTalkStub.FindPython(_root));
    }

    [Theory]
    [InlineData(@"C:\EkE2E", "http://127.0.0.1:7851", 7851, null)]
    [InlineData(@"C:\EkE2E", "http://localhost:7900/", 7900, null)]
    [InlineData(@"C:\Ek E2E", "http://127.0.0.1:7851", 0, @"the install root 'C:\Ek E2E' contains a space (the installer starts 'python -u <path>' unquoted)")]
    [InlineData(@"C:\EkÄ", "http://127.0.0.1:7851", 0, @"the install root 'C:\EkÄ' is not ASCII (cmd reads the stub's conda.bat in the OEM code page)")]
    [InlineData(@"C:\EkE2E", "http://192.0.2.10:7851", 0, "AllTalk URL 'http://192.0.2.10:7851' is not loopback")]
    [InlineData(@"C:\EkE2E", "not a url", 0, "AllTalk URL 'not a url' is not loopback")]
    public void Check_PortFromTheLoopbackUrl_ElseWhyNot(string root, string url, int port, string? blocker)
    {
        var (p, b) = E2eAllTalkStub.Check(root, url);
        Assert.Equal(blocker, b);
        Assert.Equal(port, p);
    }
}
