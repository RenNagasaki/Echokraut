using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional.GameVoice;

namespace Echokraut.Services;

/// <summary>
/// Game-data side of the game-voice characters for the UI: tokens with sample texts, the resolution of
/// a live speaker, npc search. Implemented by the game-voice reference service. Text and ids only:
/// nothing here decodes or plays game audio.
/// </summary>
public interface IGameVoiceCharacterLookup
{
    /// <summary>False with the game-voice opt-in off: no text index is built.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Every speaker token of the language's text index: clip count, up to three sample texts, explicit
    /// owner id, derived owner id, automatic English owner, ignored, conflict. Empty when not
    /// <see cref="IsAvailable"/>.
    /// </summary>
    Task<IReadOnlyList<GameVoiceTokenInfo>> GetTokensAsync(ClientLanguage language, CancellationToken ct);

    /// <summary>
    /// Speakers whose tokens are owned only automatically by their English name (no explicit, derived, ignored or
    /// conflicting token), sorted by English name; generic names excluded. Empty when not <see cref="IsAvailable"/>.
    /// </summary>
    Task<IReadOnlyList<GameVoiceAutomaticSpeaker>> GetAutomaticSpeakersAsync(ClientLanguage language, CancellationToken ct);

    /// <summary>The speaker maps of a language were (re)built: after a first index build and after character edits.</summary>
    event Action? SpeakerMapsChanged;

    /// <summary>Effective tokens of a character (explicit + derived, minus ignored and conflicting); empty when not available.</summary>
    Task<IReadOnlyList<string>> TokensOfCharacterAsync(string characterId, ClientLanguage language, CancellationToken ct);

    /// <summary>
    /// Resolves a live speaker: character id or null, source
    /// (<c>NpcId|Name|ContextName|Automatic|Disabled|Conflict|None|Unavailable</c>) and tokens.
    /// <see cref="GameVoiceResolutionSource.Unavailable"/> when not available.
    /// </summary>
    Task<GameVoiceSpeakerResolution> ResolveAsync(GameVoiceSpeaker speaker, CancellationToken ct);

    /// <summary>
    /// ENpcResident rows whose name in <paramref name="language"/> contains <paramref name="query"/>,
    /// at most <paramref name="max"/>. Uses the cached npc names only, never builds the text index;
    /// works with the opt-in off.
    /// </summary>
    IReadOnlyList<GameVoiceNpcInfo> SearchNpcs(string query, ClientLanguage language, int max);

    /// <summary>Ids carrying <paramref name="name"/> in any client language (names only; works with the opt-in off).</summary>
    IReadOnlyList<uint> NpcIdsForName(string name);

    /// <summary>
    /// Story context of the last line the reference service resolved in <paramref name="language"/>
    /// (memory only); null when none or when not available.
    /// </summary>
    StoryContext? LastLineContext(ClientLanguage language);
}
