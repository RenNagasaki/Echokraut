using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Echokraut.Helper.Functional;

namespace Echokraut.DataClasses;

/// <summary>
/// <c>GameVoiceCharacters.json</c>: the developer-maintained base of game-voice characters (embedded,
/// remote copy on <c>main</c>). A game-voice character defines "the same NPC" for the game-voice
/// reference: its npc ids, names, speaker tokens, context names and voice-actor splits.
/// Text only, never audio.
/// </summary>
public sealed class GameVoiceCharacterFile
{
    /// <summary>Highest file version this build reads.</summary>
    public const int SupportedVersion = 1;

    [JsonPropertyName("version")]
    public int Version { get; set; } = SupportedVersion;

    /// <summary>Names shared by many NPCs (<c>???</c>): refused as plain names, allowed as context names.</summary>
    [JsonPropertyName("genericNames")]
    public List<string> GenericNames { get; set; } = new();

    /// <summary>Tokens that are nobody's game voice (narrators, tokens shared by several characters).</summary>
    [JsonPropertyName("ignoredTokens")]
    public List<GameVoiceCharacterIgnoredToken> IgnoredTokens { get; set; } = new();

    [JsonPropertyName("characters")]
    public List<GameVoiceCharacterEntry> Characters { get; set; } = new();
}

/// <summary>One game-voice character of the base file.</summary>
public sealed class GameVoiceCharacterEntry
{
    /// <summary>Stable slug (<see cref="Helper.Functional.GameVoice.GameVoiceCharacterId"/>).</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>ENpcResident row ids, language independent.</summary>
    [JsonPropertyName("npcIds")]
    public List<uint> NpcIds { get; set; } = new();

    /// <summary>Plain names in any client language, matched normalized.</summary>
    [JsonPropertyName("names")]
    public List<string> Names { get; set; } = new();

    /// <summary>Speaker tokens in <see cref="VoiceExtractKey.Normalize"/> form.</summary>
    [JsonPropertyName("tokens")]
    public List<string> Tokens { get; set; } = new();

    [JsonPropertyName("contextNames")]
    public List<GameVoiceCharacterContextName> ContextNames { get; set; } = new();

    [JsonPropertyName("splits")]
    public List<GameVoiceCharacterSplit> Splits { get; set; } = new();

    [JsonPropertyName("disabled")]
    public bool Disabled { get; set; }

    [JsonPropertyName("comment")]
    public string Comment { get; set; } = string.Empty;
}

/// <summary>
/// A name that belongs to the character only under a condition (disguises, "???" scenes): quest ids
/// and/or a story patch range. At least one condition is required.
/// </summary>
public sealed class GameVoiceCharacterContextName
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary><c>DE|EN|FR|JA</c>, empty = any client language.</summary>
    [JsonPropertyName("language")]
    public string Language { get; set; } = string.Empty;

    /// <summary>Quest row ids (65536+); match only for a line attributed to that quest.</summary>
    [JsonPropertyName("questIds")]
    public List<uint> QuestIds { get; set; } = new();

    /// <summary>Boundary token (<c>06100</c>) the line's story patch must have reached; empty = no bound.</summary>
    [JsonPropertyName("fromPatch")]
    public string FromPatch { get; set; } = string.Empty;

    /// <summary>Boundary token the line's story patch must NOT have reached; empty = no bound.</summary>
    [JsonPropertyName("toPatch")]
    public string ToPatch { get; set; } = string.Empty;

    [JsonIgnore]
    public bool HasCondition => QuestIds?.Count > 0 || !string.IsNullOrEmpty(FromPatch) || !string.IsNullOrEmpty(ToPatch);

    /// <summary>Identity used for add/remove, conflicts and origins: normalized name, language, sorted quests, bounds.</summary>
    public string MatchKey() =>
        $"{VoiceExtractKey.Normalize(Name ?? "")}|{(Language ?? "").ToUpperInvariant()}|" +
        $"{string.Join(",", (QuestIds ?? new List<uint>()).Distinct().OrderBy(q => q))}|{FromPatch ?? ""}|{ToPatch ?? ""}";

    public GameVoiceCharacterContextName Clone() => new()
    {
        Name = Name ?? string.Empty,
        Language = Language ?? string.Empty,
        QuestIds = new List<uint>(QuestIds ?? new List<uint>()),
        FromPatch = FromPatch ?? string.Empty,
        ToPatch = ToPatch ?? string.Empty,
    };
}

/// <summary>Voice-actor split of a character in one dub language (fed into <c>EchoScd.VoiceActorSplits</c>).</summary>
public sealed class GameVoiceCharacterSplit
{
    [JsonPropertyName("language")]
    public string Language { get; set; } = string.Empty;

    /// <summary>First patch of each new actor as 5-digit tokens, strictly ascending; empty in an edit = no split.</summary>
    [JsonPropertyName("boundaryPatches")]
    public List<string> BoundaryPatches { get; set; } = new();

    [JsonPropertyName("comment")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Comment { get; set; }

    public GameVoiceCharacterSplit Clone() => new()
    {
        Language = Language ?? string.Empty,
        BoundaryPatches = new List<string>(BoundaryPatches ?? new List<string>()),
        Comment = Comment,
    };
}

/// <summary>A token that is nobody's game voice.</summary>
public sealed class GameVoiceCharacterIgnoredToken
{
    [JsonPropertyName("token")]
    public string Token { get; set; } = string.Empty;

    [JsonPropertyName("comment")]
    public string Comment { get; set; } = string.Empty;
}
