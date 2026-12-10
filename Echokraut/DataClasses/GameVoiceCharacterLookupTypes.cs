using System.Collections.Generic;

namespace Echokraut.DataClasses;

/// <summary>How a live speaker was resolved to game-voice tokens.</summary>
public enum GameVoiceResolutionSource
{
    /// <summary>A game-voice character owns one of the speaker's npc ids.</summary>
    NpcId,
    /// <summary>A game-voice character has the speaker's name (or an English name of its ids).</summary>
    Name,
    /// <summary>A context name of a game-voice character matched the line's story context.</summary>
    ContextName,
    /// <summary>No character: tokens owned by the speaker's English names.</summary>
    Automatic,
    /// <summary>The matching character is disabled: no game voice.</summary>
    Disabled,
    /// <summary>Several characters or a conflicting item matched: no game voice.</summary>
    Conflict,
    /// <summary>Nothing matched.</summary>
    None,
    /// <summary>The game-voice reference is switched off; nothing was looked up.</summary>
    Unavailable,
}

/// <summary>Result of the pure character match (resolution steps 2-4).</summary>
/// <param name="CharacterId">The matched character; null for <see cref="GameVoiceResolutionSource.None"/> and <see cref="GameVoiceResolutionSource.Conflict"/>.</param>
public sealed record GameVoiceCharacterMatch(string? CharacterId, GameVoiceResolutionSource Source)
{
    public static readonly GameVoiceCharacterMatch None = new(null, GameVoiceResolutionSource.None);
    public static readonly GameVoiceCharacterMatch Conflict = new(null, GameVoiceResolutionSource.Conflict);
}

/// <summary>Full resolution of a live speaker: character (or null), how, and the tokens it may use.</summary>
public sealed record GameVoiceSpeakerResolution(string? CharacterId, GameVoiceResolutionSource Source, IReadOnlyList<string> Tokens);

/// <summary>
/// One speaker token of a language's text index for the token pick list. Text only, no audio.
/// </summary>
/// <param name="Token">Normalized token.</param>
/// <param name="ClipCount">Voiced lines of the token.</param>
/// <param name="SampleTexts">Up to three line texts.</param>
/// <param name="ExplicitOwnerId">Character listing the token explicitly, or null.</param>
/// <param name="DerivedOwnerId">Character the token is derived into (through its ids or names), or null.</param>
/// <param name="AutoOwnerEnglishName">Normalized English name owning it automatically, or null.</param>
/// <param name="Ignored">The token is in the ignored list.</param>
/// <param name="Conflict">Explicit or derived <see cref="GameVoiceCharacterConflictKind.TokenInTwo"/>; null = none.</param>
public sealed record GameVoiceTokenInfo(
    string Token,
    int ClipCount,
    IReadOnlyList<string> SampleTexts,
    string? ExplicitOwnerId,
    string? DerivedOwnerId,
    string? AutoOwnerEnglishName,
    bool Ignored,
    GameVoiceCharacterConflictKind? Conflict);

/// <summary>A speaker whose tokens nobody but its English name owns: listed in the characters window, taken over to edit.</summary>
/// <param name="Owner">Normalized English full name owning the tokens (the stable key).</param>
/// <param name="EnglishName">Readable English name (lowest npc row with that name and a client name).</param>
/// <param name="Name">Name in the client language of that row; the English name when it has none.</param>
/// <param name="Tokens">Its tokens, sorted.</param>
/// <param name="ClipCount">Voiced lines of all its tokens.</param>
public sealed record GameVoiceAutomaticSpeaker(string Owner, string EnglishName, string Name, IReadOnlyList<string> Tokens, int ClipCount);

/// <summary>An ENpcResident row for the npc id pick list.</summary>
/// <param name="Name">Name in the requested client language.</param>
/// <param name="EnglishName">English name of the row ("" when it has none).</param>
public sealed record GameVoiceNpcInfo(uint NpcId, string Name, string EnglishName);
