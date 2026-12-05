using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Echokraut.DataClasses;

namespace Echokraut.Helper.Functional;

/// <summary>
/// Texts and the installer gate of the OmniVoice diffusion steps option: the dropdown entries, the
/// status line under it (which value the running wrapper really uses), and whether an installer
/// forwards the value to the wrapper at all.
/// </summary>
public static class OmniVoiceStepsText
{
    internal const string Caption = "OmniVoice: diffusion steps";
    internal const string Fastest = "8 - fastest, may drop words on short lines";
    internal const string Recommended = "16 - recommended";
    internal const string Slowest = "32 - slowest, marginally better";
    internal const string RunningFormat = "Running with {0} diffusion steps";
    internal const string MismatchFormat =
        "Running with {0} diffusion steps - {1} takes effect after the next installer update (comes with a plugin update)";

    /// <summary>Every fixed key, for the translation test.</summary>
    internal static readonly string[] Keys = [Caption, Fastest, Recommended, Slowest, RunningFormat, MismatchFormat];

    /// <summary>First installer release that passes <c>--omnivoice-steps</c> to the wrapper.</summary>
    public const string MinInstallerVersion = "1.3.4.0";

    private const string InstallerTagPrefix = "ELI-";

    /// <summary>The dropdown entries 8 / 16 / 32, in that order, all selectable.</summary>
    public static IReadOnlyList<PocketOption> Options(Func<string, string> loc) =>
        EchokrauTtsData.OmniVoiceStepOptions.Select(steps => new PocketOption(steps, loc(steps switch
        {
            8 => Fastest,
            16 => Recommended,
            _ => Slowest,
        }), true)).ToList();

    /// <summary>
    /// Status line: empty while not running or while the active value is unknown; the running text when
    /// the wrapper uses the selected value; otherwise the mismatch text (active value, then selected).
    /// </summary>
    /// <param name="installedInstallerVersion">Installer on disk; part of the UI contract, the text does
    /// not depend on it today.</param>
    public static string Status(int selected, int? active, bool running, string installedInstallerVersion,
        Func<string, string> loc)
    {
        if (!running || active is not { } value) return string.Empty;
        var activeText = value.ToString(CultureInfo.InvariantCulture);
        return value == selected
            ? string.Format(loc(RunningFormat), activeText)
            : string.Format(loc(MismatchFormat), activeText, selected.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// True when <paramref name="installerVersion"/> (with or without the <c>ELI-</c> tag prefix) is at
    /// least <see cref="MinInstallerVersion"/>, or empty/unparseable: an unknown version must not block.
    /// </summary>
    public static bool InstallerPassesSteps(string? installerVersion)
    {
        var version = installerVersion?.Trim() ?? string.Empty;
        // Strip first: IsAtLeast treats an unparseable side as passing, so "ELI-1.3.3.0" would pass.
        if (version.StartsWith(InstallerTagPrefix, StringComparison.OrdinalIgnoreCase))
            version = version[InstallerTagPrefix.Length..];
        return WrapperUpdatePolicy.IsAtLeast(version, MinInstallerVersion);
    }
}
