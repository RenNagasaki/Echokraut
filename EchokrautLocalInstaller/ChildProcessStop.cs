using System;
using System.Diagnostics;


/// <summary>Ends a child process with its tree; nothing that fails before the kill may skip it.</summary>
internal static class ChildProcessStop
{
    public static void KillTree(Process process, Action<string> log)
    {
        // CancelOutputRead throws when no read is running (never begun or already ended); it used to share a
        // try with the kill, so that exception left the wrapper tree alive.
        try { process.CancelOutputRead(); } catch (InvalidOperationException) { }
        try { process.CancelErrorRead(); } catch (InvalidOperationException) { }
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or AggregateException or System.ComponentModel.Win32Exception)
        {
            log($"Killing pid {SafeId(process)} with its tree failed: {ex.Message}");
        }
    }

    private static string SafeId(Process process)
    {
        try { return process.Id.ToString(); }
        catch (InvalidOperationException) { return "?"; }
    }
}
