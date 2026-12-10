using System;
using System.Collections.Generic;
using System.Diagnostics;
using Xunit;

public class ChildProcessStopTests
{
    private static Process StartLongRunning()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c ping -n 60 127.0.0.1")
            : new ProcessStartInfo("/bin/sleep", "60");
        info.UseShellExecute = false;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.CreateNoWindow = true;
        return Process.Start(info)!;
    }

    [Fact]
    public void KillTree_KillsEvenWhenNoOutputReadWasRunning()
    {
        using var process = StartLongRunning();
        var log = new List<string>();

        ChildProcessStop.KillTree(process, log.Add);

        Assert.True(process.WaitForExit(10_000));
        Assert.Empty(log);
    }

    [Fact]
    public void KillTree_KillsWhileOutputIsRead()
    {
        using var process = StartLongRunning();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        ChildProcessStop.KillTree(process, _ => { });

        Assert.True(process.WaitForExit(10_000));
    }
}
