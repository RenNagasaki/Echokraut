using System;
using System.Collections.Generic;
using Echokraut.DataClasses;

namespace Echokraut.Helper.Functional;

/// <summary>
/// What the in-dialog voice dropdown (<c>DialogTalkController</c>) offers for a speaker and when it has to be rebuilt.
/// The controller only writes the result into its nodes; the E2E scenario <c>dialog-voice-dropdown</c> checks the
/// same decision without the game.
/// </summary>
public static class DialogVoiceDropdown
{
    /// <summary>
    /// What the dropdown was built for. The speaker alone is not enough: the voice LIST can change underneath
    /// (voices reloaded, added, removed - tracked by <see cref="Services.INpcDataService.VoicesRevision"/>) and so can
    /// the speaker's ASSIGNED voice (changed in the Voice Clip Manager's Edit Character popup, which mutates the very
    /// same <see cref="NpcMapData"/> instance). Keying on the speaker only left the dropdown showing a list and a
    /// selection that no longer existed. The assigned voice compares case-insensitively.
    /// </summary>
    public readonly record struct Key(string Speaker, int VoicesRevision, string AssignedVoice)
    {
        public bool Equals(Key other) =>
            Speaker == other.Speaker
            && VoicesRevision == other.VoicesRevision
            && string.Equals(AssignedVoice, other.AssignedVoice, StringComparison.OrdinalIgnoreCase);

        public override int GetHashCode() =>
            HashCode.Combine(Speaker, VoicesRevision, StringComparer.OrdinalIgnoreCase.GetHashCode(AssignedVoice));
    }

    /// <param name="Voices">The offered voices, positionally aligned with <paramref name="Labels"/>.</param>
    /// <param name="Labels">The dropdown options (<see cref="VoiceOptionList.BuildLabels"/>).</param>
    /// <param name="Selected">The assigned voice's label, empty when it is not offered.</param>
    public sealed record Model(List<EchokrautVoice> Voices, List<string> Labels, string Selected);

    public static Key For(NpcMapData speaker, int voicesRevision) =>
        new(speaker.ToString(), voicesRevision, speaker.voice ?? string.Empty);

    public static Model Build(NpcMapData speaker, IReadOnlyList<EchokrautVoice> allVoices)
    {
        var assignedVoiceKey = speaker.voice ?? string.Empty;
        var voices = new List<EchokrautVoice>();
        foreach (var voice in allVoices)
            if (voice.IsSelectable(speaker.Name, speaker.Gender, speaker.Race, speaker.BodyType))
                voices.Add(voice);

        // The assigned voice must be offered even when the race/gender filter would reject it
        // (a voice picked before a gender correction, or a narrator). Without this the dropdown
        // shows an empty selection and picking anything else is the only way out.
        if (assignedVoiceKey.Length > 0 && !voices.Exists(v => IsKey(v, assignedVoiceKey)))
        {
            foreach (var voice in allVoices)
            {
                if (!IsKey(voice, assignedVoiceKey)) continue;
                voices.Add(voice);
                break;
            }
        }

        // Resolve by the persisted KEY, not through NpcMapData.Voice: that getter looks the
        // key up in the character's own (possibly stale) selectable list and answers null for
        // a voice that arrived with the latest reload.
        return new Model(voices, VoiceOptionList.BuildLabels(voices), VoiceOptionList.LabelForKey(voices, assignedVoiceKey));
    }

    private static bool IsKey(EchokrautVoice voice, string key) =>
        string.Equals(voice.BackendVoice, key, StringComparison.OrdinalIgnoreCase);
}
