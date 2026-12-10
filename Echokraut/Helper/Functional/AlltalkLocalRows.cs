using System.Collections.Generic;
using Echokraut.DataClasses;

namespace Echokraut.Helper.Functional;

/// <summary>A row of the AllTalk local section (Backend tab and first-time wizard).</summary>
public enum AlltalkLocalRow { InstallPath, NoInstallHint, AutoStart, StartStop }

/// <summary>
/// Which rows the AllTalk local section shows. New AllTalk installs are no longer offered (the
/// AllTalk download is gone, EchokrauTTS replaced it), so there is never an install row: an existing
/// install gets auto-start and start/stop, everything else the <see cref="NoInstallHint"/>.
/// </summary>
public static class AlltalkLocalRows
{
    public const string NoInstallHint =
        "AllTalk can no longer be installed. Use EchokrauTTS, or connect to your own AllTalk server in Remote mode.";

    /// <summary>A usable local install: the persisted flag AND the folder on disk
    /// (<paramref name="installed"/> = <c>TtsInstallDetection.IsAllTalkInstalled</c>).</summary>
    public static bool HasInstall(Configuration config, bool installed) => config.Alltalk.LocalInstall && installed;

    public static IReadOnlyList<AlltalkLocalRow> For(Configuration config, bool installed) =>
        HasInstall(config, installed)
            ? [AlltalkLocalRow.InstallPath, AlltalkLocalRow.AutoStart, AlltalkLocalRow.StartStop]
            : [AlltalkLocalRow.InstallPath, AlltalkLocalRow.NoInstallHint];
}
