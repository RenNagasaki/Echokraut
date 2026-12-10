using System;
using Echokraut.DataClasses;

namespace Echokraut.Helper.Functional;

/// <summary>
/// State of the Talk toolbar's Mute checkbox (<c>DialogTalkController</c>). Keyed by the message's
/// <see cref="VoiceMessage.NpcBaseId"/>, never by <see cref="VoiceMessage.SpeakerObj"/>: the queue drops the
/// game object as soon as the line is done, and stopping the line is exactly what ticking Mute does.
/// </summary>
public static class DialogMuteControl
{
    /// <summary>ENpcBase id the mute applies to; 0 = no speaker to mute.</summary>
    public static uint SpeakerKey(VoiceMessage? message) => message?.NpcBaseId ?? 0;

    public static bool IsEnabled(VoiceMessage? message, bool inDialog, bool isVoiced)
        => SpeakerKey(message) != 0 && inDialog && !isVoiced;

    public static bool IsChecked(VoiceMessage? message, Func<uint, bool> isMuted)
        => SpeakerKey(message) is var key && key != 0 && isMuted(key);
}
