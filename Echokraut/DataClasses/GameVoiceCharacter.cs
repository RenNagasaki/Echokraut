using System;
using System.Collections.Generic;

namespace Echokraut.DataClasses;

/// <summary>Where a merged game-voice character comes from.</summary>
public enum GameVoiceCharacterOrigin
{
    /// <summary>In the base file (possibly changed by a delta).</summary>
    Base,
    /// <summary>Created by the user.</summary>
    Own,
    /// <summary>A delta for an id the base no longer has; applied and shown.</summary>
    BaseRemoved,
    /// <summary>An own character whose data the base now fully contains; NOT applied ("drop own copy").</summary>
    SupersededByBase,
}

/// <summary>Where one item of a merged character comes from.</summary>
public enum GameVoiceItemOrigin
{
    Base,
    Own,
}

/// <summary>One item of a merged character with its origin.</summary>
public sealed record GameVoiceCharacterItem<T>(T Value, GameVoiceItemOrigin Origin);

/// <summary>
/// A game-voice character after base and local edits were merged. Immutable snapshot; whether an
/// item is usable (not in a conflict) is answered by <see cref="GameVoiceCharacterSet"/>.
/// </summary>
public sealed class GameVoiceCharacter
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required GameVoiceCharacterOrigin Origin { get; init; }

    /// <summary>A base character the user hid (delete). Not a resolution candidate.</summary>
    public bool Deleted { get; init; }

    public bool Disabled { get; init; }
    public string Comment { get; init; } = string.Empty;

    /// <summary>True when a local delta exists for this id (reset to base has something to do).</summary>
    public bool HasDelta { get; init; }

    public IReadOnlyList<GameVoiceCharacterItem<uint>> NpcIds { get; init; } = Array.Empty<GameVoiceCharacterItem<uint>>();

    /// <summary>Names as written (trimmed); compared normalized.</summary>
    public IReadOnlyList<GameVoiceCharacterItem<string>> Names { get; init; } = Array.Empty<GameVoiceCharacterItem<string>>();

    /// <summary>Tokens in <c>VoiceExtractKey.Normalize</c> form.</summary>
    public IReadOnlyList<GameVoiceCharacterItem<string>> Tokens { get; init; } = Array.Empty<GameVoiceCharacterItem<string>>();

    public IReadOnlyList<GameVoiceCharacterItem<GameVoiceCharacterContextName>> ContextNames { get; init; } =
        Array.Empty<GameVoiceCharacterItem<GameVoiceCharacterContextName>>();

    /// <summary>Effective splits, one per language; a language the user set to "no split" is absent.</summary>
    public IReadOnlyList<GameVoiceCharacterItem<GameVoiceCharacterSplit>> Splits { get; init; } =
        Array.Empty<GameVoiceCharacterItem<GameVoiceCharacterSplit>>();

    /// <summary>Takes part in validation and resolution: not hidden and not superseded by the base.</summary>
    public bool IsActive => !Deleted && Origin != GameVoiceCharacterOrigin.SupersededByBase;

    /// <summary>Owner string reported for its tokens (<c>character:&lt;id&gt;</c>), also the echoscd split key.</summary>
    public string OwnerKey => OwnerKeyOf(Id);

    public static string OwnerKeyOf(string characterId) => "character:" + characterId;
}
