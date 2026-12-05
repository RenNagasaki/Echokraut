using System.Collections.Generic;
using System.Linq;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Localization;

namespace Echokraut.Helper.Functional;

/// <summary>Status texts of the Voice Clip Manager's generation, in the game language.</summary>
public static class VoiceClipGenerationText
{
    internal const string GeneratedFormat = "{0} generated";
    internal const string NoVoiceFormat = "{0} without a voice ({1})";
    internal const string NeedLoginFormat = "{0} need a logged-in character";
    internal const string FailedFormat = "{0} failed";
    internal const string StoppedFormat = "Stopped: {0}";
    internal const string Unreachable = "Backend not reachable — nothing generated.";
    internal const string SingleNoVoiceFormat = "No voice for {0}: assign one with Edit Character.";
    internal const string SingleNeedLogin = "Log in with a character first.";
    internal const string SingleFailed = "Generation failed, see /xllog.";
    internal const string SingleDisabled = "Live generation is off (Backend tab).";
    internal const string WaitingForLive = "Generating voice clips... (paused for live dialogue)";
    internal const string Narrator = "Narrator";

    internal const int MaxNamesShown = 3;

    internal static readonly string[] Keys =
    [
        GeneratedFormat, NoVoiceFormat, NeedLoginFormat, FailedFormat, StoppedFormat, Unreachable,
        SingleNoVoiceFormat, SingleNeedLogin, SingleFailed, SingleDisabled, WaitingForLive, Narrator,
    ];

    public static string WaitingForLiveText => Loc.S(WaitingForLive);

    public static string Summary(BulkGenerationSummary summary)
    {
        if (summary.BackendUnreachable)
            return Loc.S(Unreachable);

        var parts = new List<string> { string.Format(Loc.S(GeneratedFormat), summary.Generated) };
        if (summary.NoVoice > 0)
            parts.Add(string.Format(Loc.S(NoVoiceFormat), summary.NoVoice, Names(summary.SpeakersWithoutVoice)));
        if (summary.UnresolvedPlayerName > 0)
            parts.Add(string.Format(Loc.S(NeedLoginFormat), summary.UnresolvedPlayerName));
        if (summary.Failed > 0)
            parts.Add(string.Format(Loc.S(FailedFormat), summary.Failed));

        var text = string.Join(" · ", parts);
        return summary.Stopped ? string.Format(Loc.S(StoppedFormat), text) : text;
    }

    /// <summary>Text for a single clip's result, null when it was generated (nothing to tell).</summary>
    public static string? Single(VoiceClipGenerationResult result, string speakerName) => result switch
    {
        VoiceClipGenerationResult.Generated => null,
        VoiceClipGenerationResult.NoVoice => string.Format(Loc.S(SingleNoVoiceFormat), SpeakerLabel(speakerName)),
        VoiceClipGenerationResult.UnresolvedPlayerName => Loc.S(SingleNeedLogin),
        VoiceClipGenerationResult.Disabled => Loc.S(SingleDisabled),
        _ => Loc.S(SingleFailed),
    };

    private static string Names(IReadOnlyList<string> names)
    {
        var shown = string.Join(", ", names.Take(MaxNamesShown).Select(SpeakerLabel));
        return names.Count > MaxNamesShown ? shown + ", …" : shown;
    }

    private static string SpeakerLabel(string name) => string.IsNullOrWhiteSpace(name) ? Loc.S(Narrator) : name;
}
