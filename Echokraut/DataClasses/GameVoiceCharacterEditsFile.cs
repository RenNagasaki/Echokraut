using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Echokraut.DataClasses;

/// <summary>
/// <c>&lt;pluginConfigDir&gt;/game_voice_character_edits.json</c>: the user's changes on top of the base
/// <see cref="GameVoiceCharacterFile"/>, one self-describing delta per character. This file is the
/// future Echolines payload; it is changed only by <c>GameVoiceCharacterEdits.Fold</c>.
/// </summary>
public sealed class GameVoiceCharacterEditsFile
{
    public const int SupportedVersion = 1;

    [JsonPropertyName("version")]
    public int Version { get; set; } = SupportedVersion;

    [JsonPropertyName("characters")]
    public List<GameVoiceCharacterDelta> Characters { get; set; } = new();

    [JsonPropertyName("addIgnoredTokens")]
    public List<string> AddIgnoredTokens { get; set; } = new();

    [JsonPropertyName("removeIgnoredTokens")]
    public List<string> RemoveIgnoredTokens { get; set; } = new();

    [JsonPropertyName("addGenericNames")]
    public List<string> AddGenericNames { get; set; } = new();

    [JsonPropertyName("removeGenericNames")]
    public List<string> RemoveGenericNames { get; set; } = new();

    public GameVoiceCharacterEditsFile Clone() => new()
    {
        Version = Version,
        Characters = (Characters ?? new List<GameVoiceCharacterDelta>()).Select(c => c.Clone()).ToList(),
        AddIgnoredTokens = new List<string>(AddIgnoredTokens ?? new List<string>()),
        RemoveIgnoredTokens = new List<string>(RemoveIgnoredTokens ?? new List<string>()),
        AddGenericNames = new List<string>(AddGenericNames ?? new List<string>()),
        RemoveGenericNames = new List<string>(RemoveGenericNames ?? new List<string>()),
    };
}

/// <summary>
/// The user's change of one game-voice character. <see cref="Created"/> = an own character (all its
/// data is in <see cref="Add"/>); otherwise a change of a base character.
/// </summary>
public sealed class GameVoiceCharacterDelta
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("created")]
    public bool Created { get; set; }

    /// <summary>Hides a base character: its names stop matching, its explicit tokens fall back to automatic ownership.</summary>
    [JsonPropertyName("deleted")]
    public bool Deleted { get; set; }

    /// <summary>Null = keep the base value.</summary>
    [JsonPropertyName("displayName")]
    public string? DisplayName { get; set; }

    [JsonPropertyName("disabled")]
    public bool? Disabled { get; set; }

    [JsonPropertyName("comment")]
    public string? Comment { get; set; }

    [JsonPropertyName("add")]
    public GameVoiceCharacterItems Add { get; set; } = new();

    [JsonPropertyName("remove")]
    public GameVoiceCharacterItems Remove { get; set; } = new();

    /// <summary>Replaces the base split of that language; empty patches = no split for that language.</summary>
    [JsonPropertyName("splits")]
    public List<GameVoiceCharacterSplit> Splits { get; set; } = new();

    /// <summary>Last time the delta content changed.</summary>
    [JsonPropertyName("updatedUtc")]
    public DateTime UpdatedUtc { get; set; }

    [JsonIgnore]
    public bool IsEmpty =>
        !Created && !Deleted && DisplayName == null && Disabled == null && Comment == null
        && Add.IsEmpty && Remove.IsEmpty && Splits.Count == 0;

    public GameVoiceCharacterDelta Clone() => new()
    {
        Id = Id,
        Created = Created,
        Deleted = Deleted,
        DisplayName = DisplayName,
        Disabled = Disabled,
        Comment = Comment,
        Add = (Add ?? new GameVoiceCharacterItems()).Clone(),
        Remove = (Remove ?? new GameVoiceCharacterItems()).Clone(),
        Splits = (Splits ?? new List<GameVoiceCharacterSplit>()).Select(s => s.Clone()).ToList(),
        UpdatedUtc = UpdatedUtc,
    };
}

/// <summary>Item lists of a delta (<c>add</c> / <c>remove</c>).</summary>
public sealed class GameVoiceCharacterItems
{
    [JsonPropertyName("npcIds")]
    public List<uint> NpcIds { get; set; } = new();

    [JsonPropertyName("names")]
    public List<string> Names { get; set; } = new();

    [JsonPropertyName("tokens")]
    public List<string> Tokens { get; set; } = new();

    [JsonPropertyName("contextNames")]
    public List<GameVoiceCharacterContextName> ContextNames { get; set; } = new();

    [JsonIgnore]
    public bool IsEmpty => NpcIds.Count == 0 && Names.Count == 0 && Tokens.Count == 0 && ContextNames.Count == 0;

    public GameVoiceCharacterItems Clone() => new()
    {
        NpcIds = new List<uint>(NpcIds ?? new List<uint>()),
        Names = new List<string>(Names ?? new List<string>()),
        Tokens = new List<string>(Tokens ?? new List<string>()),
        ContextNames = (ContextNames ?? new List<GameVoiceCharacterContextName>()).Select(c => c.Clone()).ToList(),
    };
}
