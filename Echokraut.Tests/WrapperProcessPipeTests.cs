using System;
using System.IO;
using System.IO.Pipes;
using System.Threading.Tasks;
using Echokraut.Services;
using Xunit;

namespace Echokraut.Tests;

public class WrapperProcessPipeTests
{
    private static readonly TimeSpan Connect = TimeSpan.FromSeconds(5);

    private static (NamedPipeServerStream Server, Task<string?> Line, InstallerPipe Pipe) Listen()
    {
        var name = "EkPipeTest_" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.In);
        var line = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            using var reader = new StreamReader(server);
            return await reader.ReadLineAsync();
        });
        return (server, line, new InstallerPipe(name));
    }

    [Fact]
    public void NoInstallerListening_IsFalse()
    {
        Assert.False(new InstallerPipe("EkPipeTest_" + Guid.NewGuid().ToString("N")).TryShutdown(Environment.ProcessId, TimeSpan.FromMilliseconds(50)));
    }

    [WindowsFact]
    public async Task ServerIsOurInstaller_GetsShutdown()
    {
        var (server, line, pipe) = Listen();
        using (server)
        {
            Assert.True(pipe.TryShutdown(Environment.ProcessId, Connect));
            Assert.Equal("shutdown", await line.WaitAsync(Connect));
        }
    }

    [WindowsFact]
    public async Task ServerIsAnotherProcess_GetsNothing()
    {
        var (server, line, pipe) = Listen();
        using (server)
        {
            Assert.False(pipe.TryShutdown(Environment.ProcessId + 1, Connect));
            Assert.Null(await line.WaitAsync(Connect));
        }
    }

    [Fact]
    public async Task ServerPidNotQueryable_SendsNothing()
    {
        if (OperatingSystem.IsWindows()) return;
        var (server, line, pipe) = Listen();
        using (server)
        {
            Assert.False(pipe.TryShutdown(Environment.ProcessId, Connect));
            Assert.Null(await line.WaitAsync(Connect));
        }
    }
}
