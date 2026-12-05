using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace Echokraut.Services;

/// <summary>
/// The local installer's stop channel: every installer since 2026-02 listens on the global named pipe
/// <c>EchokrautLocalInstaller</c> and exits on <c>shutdown</c>, killing its wrapper from its own exit handler.
/// </summary>
public interface IInstallerPipe
{
    /// <summary>
    /// Sends <c>shutdown</c> only when the pipe's server is the process <paramref name="installerProcessId"/>: the pipe
    /// name is shared by every installer on the machine (another install root, AllTalk, a custom data run).
    /// </summary>
    /// <returns>True when the message went to that installer.</returns>
    bool TryShutdown(int installerProcessId, TimeSpan connectTimeout);
}

public sealed class InstallerPipe : IInstallerPipe
{
    private const string DefaultPipeName = "EchokrautLocalInstaller";
    private readonly string _pipeName;

    /// <param name="pipeName">Tests use their own name so they never reach a real installer.</param>
    public InstallerPipe(string pipeName = DefaultPipeName) => _pipeName = pipeName;

    public bool TryShutdown(int installerProcessId, TimeSpan connectTimeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out);
            client.Connect((int)connectTimeout.TotalMilliseconds);
            if (!GetNamedPipeServerProcessId(client.SafePipeHandle.DangerousGetHandle(), out var serverId)
                || serverId != (uint)installerProcessId)
                return false;
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine("shutdown");
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException
                                       or EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverProcessId);
}
