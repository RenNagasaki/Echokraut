using KamiToolKit.Core.Enums;

namespace Echokraut.Helper.Functional;

/// <summary>
/// What one row of the Voice Clip detail list shows for a clip: its text (with the game-voice mark), the icons and
/// tooltip keys of its play and generate buttons, and which of them take clicks. Tooltips are <c>Loc</c> keys.
/// </summary>
internal static class ClipRowView
{
    public const string StopTooltip = "Stop voice clip";
    public const string PlayTooltip = "Play voice clip";
    public const string GenerateAndPlayTooltip = "Generate and play voice clip";
    public const string GenerateAgainTooltip = "Generate again";
    public const string GenerateTooltip = "Generate";

    /// <summary>
    /// The stored text, placeholders included. Clips generated from the game voice carry a mark: they stay on
    /// this PC (no .ekpack export, no Drive upload).
    /// </summary>
    public static string Text(string originalText, bool hasAudio, bool isGameVoice, string gameVoiceLabel)
        => hasAudio && isGameVoice ? $"[{gameVoiceLabel}] {originalText}" : originalText;

    public static (CircleButtonIcon Play, CircleButtonIcon Generate, string PlayTooltipKey, string GenerateTooltipKey)
        Buttons(bool hasAudio, bool isPlaying)
        => (isPlaying ? CircleButtonIcon.Mute : CircleButtonIcon.Volume,
            hasAudio ? CircleButtonIcon.Refresh : CircleButtonIcon.MusicNote,
            isPlaying ? StopTooltip : hasAudio ? PlayTooltip : GenerateAndPlayTooltip,
            hasAudio ? GenerateAgainTooltip : GenerateTooltip);

    /// <summary>Generation needs a live backend and no batch running.</summary>
    public static bool CanGenerate(bool liveGeneration, bool isGenerating) => liveGeneration && !isGenerating;

    /// <summary>
    /// Play takes clicks while it can stop the clip, play a saved file, or generate the missing one first.
    /// </summary>
    public static bool CanPlay(bool hasAudio, bool isPlaying, bool liveGeneration, bool isGenerating)
        => isPlaying || hasAudio || CanGenerate(liveGeneration, isGenerating);
}
