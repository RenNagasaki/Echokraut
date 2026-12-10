namespace Echokraut.Enums;

/// <summary>Why a Voice Clip Manager generation ended the way it did — shown to the user, not only logged.</summary>
public enum VoiceClipGenerationResult
{
    Generated,
    /// <summary>No voice assigned and none of the loaded voices fits the speaker.</summary>
    NoVoice,
    /// <summary>The text still carries a player-name placeholder because no character is logged in.</summary>
    UnresolvedPlayerName,
    BackendFailed,
    /// <summary>Live generation is off (instance type None).</summary>
    Disabled,
    /// <summary>A live line took the engine over; the clip was not saved and can be retried.</summary>
    Preempted,
}
