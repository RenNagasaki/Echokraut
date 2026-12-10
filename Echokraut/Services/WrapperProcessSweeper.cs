using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echotools.Logging.Enums;
using Echotools.Logging.Services;

namespace Echokraut.Services;

/// <summary>One running process as the sweeper sees it. <see cref="CommandLine"/> is only read for uv and python.</summary>
public sealed record SystemProcess(int Id, int ParentId, DateTime StartTime, string? ImagePath, string? CommandLine);

/// <summary>The process list and the kill, behind a seam so the selection can be tested without real processes.</summary>
public interface ISystemProcessTable
{
    /// <summary>Every process visible to this user; entries without access have a null image path.</summary>
    IReadOnlyList<SystemProcess> Snapshot();

    /// <summary>Kills the process if it is still the one of the snapshot (same start time).</summary>
    void Kill(SystemProcess process);

    /// <summary>True when the process is gone within <paramref name="timeout"/>.</summary>
    bool WaitForExit(SystemProcess process, TimeSpan timeout);
}

/// <summary>
/// Ends every process that still runs from a local EchokrauTTS install: the installer, uv, the bootstrap and server
/// interpreters (whose images live in uv's python folder outside the root) and all their descendants.
/// </summary>
public interface IWrapperProcessSweeper
{
    /// <summary>Kills what belongs to <paramref name="installRoot"/> and waits up to <paramref name="budget"/> for it to exit.</summary>
    /// <returns>True when nothing of the install is left running.</returns>
    bool Sweep(string installRoot, TimeSpan budget, EKEventId eventId);
}

public sealed class WrapperProcessSweeper : IWrapperProcessSweeper
{
    // The developer's wrapper test venv (tools/e2e/wrapper-cli) runs from the same root and is never ours to end.
    private const string DeveloperTestVenv = ".venv-test";

    private static readonly System.Text.RegularExpressions.Regex WindowsAbsolute =
        new(@"^([A-Za-z]:[\\/]|\\\\[^\\]+\\[^\\]+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private readonly ILogService _log;
    private readonly ISystemProcessTable? _table;
    private readonly int _selfId;
    private readonly TimeProvider _time;

    /// <param name="table">Null where the processes of the install are not visible (Linux under Wine).</param>
    public WrapperProcessSweeper(ILogService log, ISystemProcessTable? table, int selfId, TimeProvider? time = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _table = table;
        _selfId = selfId;
        _time = time ?? TimeProvider.System;
    }

    public bool Sweep(string installRoot, TimeSpan budget, EKEventId eventId)
    {
        if (_table == null) return true;
        var folders = OwnedFolders(installRoot);
        if (folders == null)
        {
            _log.Warning(nameof(Sweep), $"Not sweeping: install root '{installRoot}' is not an absolute path.", eventId);
            return false;
        }

        List<SystemProcess> targets;
        try
        {
            targets = Select(_table.Snapshot(), folders, _selfId);
        }
        catch (Exception ex)
        {
            _log.Warning(nameof(Sweep), $"Could not list processes: {ex.Message}", eventId);
            return false;
        }
        if (targets.Count == 0) return true;

        foreach (var process in targets)
        {
            try
            {
                _log.Info(nameof(Sweep), $"Ending leftover {process.ImagePath ?? "?"} (pid {process.Id})", eventId);
                _table.Kill(process);
            }
            catch (Exception ex)
            {
                _log.Warning(nameof(Sweep), $"Could not end pid {process.Id}: {ex.Message}", eventId);
            }
        }

        var deadline = _time.GetUtcNow() + budget;
        var allGone = true;
        foreach (var process in targets)
        {
            var left = deadline - _time.GetUtcNow();
            try
            {
                if (_table.WaitForExit(process, left > TimeSpan.Zero ? left : TimeSpan.Zero)) continue;
                _log.Warning(nameof(Sweep), $"pid {process.Id} still runs after the sweep", eventId);
            }
            catch (Exception ex)
            {
                _log.Warning(nameof(Sweep), $"Could not wait for pid {process.Id}: {ex.Message}", eventId);
            }
            allGone = false;
        }
        return allGone;
    }

    /// <summary>The folders whose processes belong to the install, each ending in a separator; null for an unusable root.</summary>
    internal static IReadOnlyList<string>? OwnedFolders(string? installRoot)
    {
        // Windows rules on every host: the sweep only ever runs on Windows, the tests run anywhere.
        if (string.IsNullOrWhiteSpace(installRoot) || !WindowsAbsolute.IsMatch(installRoot)) return null;
        var root = installRoot.Replace('/', '\\').TrimEnd('\\');
        return new[]
        {
            $"{root}\\echokrautts\\",
            $"{root}\\{LocalInstallerProvisioner.InstallerFolderName}\\",
        };
    }

    /// <summary>
    /// The processes to end: image under one of <paramref name="folders"/>, or uv/python with one of them in its
    /// command line, plus all descendants; never <paramref name="selfId"/> or its ancestors, never the developer test venv.
    /// </summary>
    internal static List<SystemProcess> Select(IReadOnlyList<SystemProcess> processes, IReadOnlyList<string> folders, int selfId)
    {
        var byId = processes.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
        var protectedIds = new HashSet<int>();
        for (var id = selfId; byId.TryGetValue(id, out var p) && protectedIds.Add(id); id = p.ParentId) { }
        protectedIds.Add(selfId);

        var children = processes.GroupBy(p => p.ParentId).ToDictionary(g => g.Key, g => g.ToList());
        var selected = new Dictionary<int, SystemProcess>();
        var stack = new Stack<SystemProcess>(processes.Where(p => IsOwned(p, folders)));
        while (stack.Count > 0)
        {
            var p = stack.Pop();
            if (protectedIds.Contains(p.Id) || IsDeveloperTest(p) || !selected.TryAdd(p.Id, p)) continue;
            if (!children.TryGetValue(p.Id, out var kids)) continue;
            // A child older than its parent sits on a reused parent id and is not really its child.
            foreach (var kid in kids.Where(k => k.StartTime >= p.StartTime)) stack.Push(kid);
        }
        return selected.Values.OrderBy(p => p.StartTime).ToList();
    }

    private static bool IsOwned(SystemProcess p, IReadOnlyList<string> folders)
    {
        if (p.ImagePath != null && folders.Any(f => p.ImagePath.StartsWith(f, StringComparison.OrdinalIgnoreCase))) return true;
        return IsInterpreter(p.ImagePath) && p.CommandLine != null
               && folders.Any(f => p.CommandLine.Contains(f, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsInterpreter(string? imagePath)
    {
        var name = Path.GetFileName(imagePath?.Replace('\\', '/') ?? "");
        return name.Equals("uv.exe", StringComparison.OrdinalIgnoreCase)
               || (name.StartsWith("python", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsDeveloperTest(SystemProcess p) =>
        (p.ImagePath?.Contains(DeveloperTestVenv, StringComparison.OrdinalIgnoreCase) ?? false)
        || (p.CommandLine?.Contains(DeveloperTestVenv, StringComparison.OrdinalIgnoreCase) ?? false);
}
