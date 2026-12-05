using System;
using System.Diagnostics;

namespace Echokraut.Services;

/// <summary>The installer process <see cref="EchokrauTtsInstanceService"/> launches, behind a seam so tests
/// can stand in for it.</summary>
public interface IWrapperProcess : IDisposable
{
    int Id { get; }

    bool HasExited { get; }

    /// <returns>True when the process exited within <paramref name="milliseconds"/>.</returns>
    bool WaitForExit(int milliseconds);

    void WaitForExit();

    /// <summary>Kills the process and its children.</summary>
    void Kill();
}

public sealed class WrapperProcess : IWrapperProcess
{
    private readonly Process _process;

    private WrapperProcess(Process process) => _process = process;

    public static IWrapperProcess Start(ProcessStartInfo startInfo)
    {
        var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
            return new WrapperProcess(process);
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    public int Id => _process.Id;

    public bool HasExited => _process.HasExited;

    public bool WaitForExit(int milliseconds) => _process.WaitForExit(milliseconds);

    public void WaitForExit() => _process.WaitForExit();

    public void Kill() => _process.Kill(true);

    public void Dispose() => _process.Dispose();
}
