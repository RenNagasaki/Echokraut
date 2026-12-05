using System;
using System.Collections.Generic;
using System.Linq;
using Echokraut.DataClasses;

namespace Echokraut.Helper.Functional;

internal static class VoiceListView
{
    public const int SliderMax = 200;

    // The default string comparer on purpose: the E2E oracle sorts the same way in the same process.
    public static List<EchokrautVoice> Filter(IEnumerable<EchokrautVoice> voices, string? search)
    {
        var matches = string.IsNullOrEmpty(search)
            ? voices
            : voices.Where(v =>
                v.VoiceName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (v.Note ?? "").Contains(search, StringComparison.OrdinalIgnoreCase));
        return matches.OrderBy(v => v.VoiceName).ToList();
    }

    public static string Label(EchokrautVoice voice, string narratorKey, string narratorText)
        => !string.IsNullOrEmpty(narratorKey) && voice.BackendVoice == narratorKey
            ? $"{voice.VoiceName} ({narratorText})"
            : voice.VoiceName;

    public static int ToSlider(float volume)
        => Math.Clamp((int)MathF.Round(volume * 100), 0, SliderMax);

    public static float FromSlider(int value) => value / 100.0f;

    public static int ClampFirstRow(int first, int total, int capacity)
        => Math.Clamp(first, 0, Math.Max(0, total - capacity));
}
