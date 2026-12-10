using Echokraut.Localization;

namespace Echokraut.Helper.Functional;

/// <summary>
/// The Voices tab's line under "Build index" (game voice): how many voiced speakers still lack a current index.
/// Shared by the window and the E2E part <c>game-voice:after-reload</c>, which expects exactly this text.
/// </summary>
public static class GameVoiceIndexHint
{
    public const string AllCurrent = "Every voiced NPC has a current game-voice index.";
    public const string OutdatedFormat = "{0} voiced speaker(s) without a current index (new game patch or first run).";

    /// <summary>Empty while the count is unknown (&lt; 0) or the option is off.</summary>
    public static string Text(int outdated, bool enabled) =>
        outdated < 0 || !enabled ? ""
        : outdated == 0 ? Loc.S(AllCurrent)
        : string.Format(Loc.S(OutdatedFormat), outdated);
}
