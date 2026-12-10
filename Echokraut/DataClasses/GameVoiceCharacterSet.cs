using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Echokraut.Helper.Functional;

namespace Echokraut.DataClasses;

/// <summary>A character that carries a looked-up item; <see cref="Conflicted"/> = the item is in an error-level conflict.</summary>
public sealed record GameVoiceCharacterHit(GameVoiceCharacter Character, bool Conflicted);

/// <summary>A context name of a character that carries the looked-up name.</summary>
public sealed record GameVoiceContextNameHit(GameVoiceCharacter Character, GameVoiceCharacterContextName ContextName, bool Conflicted);

/// <summary>
/// Merged and validated snapshot of all game-voice characters (built by <c>GameVoiceCharacterMerge.Build</c>).
/// Immutable. Lookups consider active characters only (not hidden, not superseded by the base).
/// </summary>
public sealed class GameVoiceCharacterSet
{
    private enum ItemCategory { Token, NpcId, Name, ContextName, Character }

    private readonly Dictionary<string, GameVoiceCharacter> _byId;
    private readonly Dictionary<string, List<GameVoiceCharacter>> _byToken = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, List<GameVoiceCharacter>> _byNpcId = new();
    private readonly Dictionary<string, List<GameVoiceCharacter>> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(GameVoiceCharacter Character, GameVoiceCharacterContextName ContextName)>> _contextByName =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _unusable = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ignored;
    private readonly HashSet<string> _generic;
    private readonly Dictionary<string, string> _explicitTokenOwners = new(StringComparer.Ordinal);

    public static readonly GameVoiceCharacterSet Empty = new(
        Array.Empty<GameVoiceCharacter>(), Array.Empty<GameVoiceCharacterItem<string>>(),
        Array.Empty<GameVoiceCharacterItem<string>>(), Array.Empty<GameVoiceCharacterConflict>());

    /// <param name="ignoredTokens">Normalized tokens.</param>
    /// <param name="genericNames">Names as written; matched normalized.</param>
    public GameVoiceCharacterSet(
        IReadOnlyList<GameVoiceCharacter> characters,
        IReadOnlyList<GameVoiceCharacterItem<string>> ignoredTokens,
        IReadOnlyList<GameVoiceCharacterItem<string>> genericNames,
        IReadOnlyList<GameVoiceCharacterConflict> conflicts)
    {
        Characters = characters ?? throw new ArgumentNullException(nameof(characters));
        IgnoredTokens = ignoredTokens ?? throw new ArgumentNullException(nameof(ignoredTokens));
        GenericNames = genericNames ?? throw new ArgumentNullException(nameof(genericNames));
        Conflicts = conflicts ?? throw new ArgumentNullException(nameof(conflicts));

        _byId = new Dictionary<string, GameVoiceCharacter>(StringComparer.Ordinal);
        foreach (var c in characters) _byId.TryAdd(c.Id, c);
        _ignored = new HashSet<string>(ignoredTokens.Select(t => VoiceExtractKey.Normalize(t.Value)), StringComparer.Ordinal);
        _generic = new HashSet<string>(genericNames.Select(n => VoiceExtractKey.Normalize(n.Value)), StringComparer.Ordinal);

        foreach (var conflict in conflicts.Where(c => !c.IsWarning))
            foreach (var item in conflict.Items)
                _unusable.Add(Key(CategoryOf(conflict.Kind), item.CharacterId, item.ItemKey));

        foreach (var c in characters.Where(c => c.IsActive))
        {
            foreach (var t in c.Tokens) AddTo(_byToken, t.Value, c);
            foreach (var id in c.NpcIds) AddTo(_byNpcId, id.Value, c);
            foreach (var n in c.Names)
            {
                var normalized = VoiceExtractKey.Normalize(n.Value);
                if (normalized.Length > 0 && !_generic.Contains(normalized)) AddTo(_byName, normalized, c);
            }
            foreach (var cn in c.ContextNames)
            {
                if (!cn.Value.HasCondition) continue;
                var normalized = VoiceExtractKey.Normalize(cn.Value.Name);
                if (normalized.Length == 0) continue;
                if (!_contextByName.TryGetValue(normalized, out var list)) _contextByName[normalized] = list = new();
                list.Add((c, cn.Value));
            }
        }

        foreach (var (token, owners) in _byToken)
        {
            if (owners.Count != 1 || _ignored.Contains(token)) continue;
            if (_unusable.Contains(Key(ItemCategory.Token, owners[0].Id, token))) continue;
            _explicitTokenOwners[token] = owners[0].Id;
        }
    }

    /// <summary>All characters including hidden and superseded ones (the list window shows them).</summary>
    public IReadOnlyList<GameVoiceCharacter> Characters { get; }

    /// <summary>Normalized tokens that are nobody's game voice, with origin.</summary>
    public IReadOnlyList<GameVoiceCharacterItem<string>> IgnoredTokens { get; }

    public IReadOnlyList<GameVoiceCharacterItem<string>> GenericNames { get; }

    /// <summary>Validation findings of the explicit data (errors and warnings).</summary>
    public IReadOnlyList<GameVoiceCharacterConflict> Conflicts { get; }

    /// <summary>Usable explicit token -> character id (not ignored, not in conflict). Includes disabled characters.</summary>
    public IReadOnlyDictionary<string, string> ExplicitTokenOwners => _explicitTokenOwners;

    public GameVoiceCharacter? Find(string id) => _byId.GetValueOrDefault(id ?? "");

    public bool IsGenericName(string? name) => _generic.Contains(VoiceExtractKey.Normalize(name ?? ""));

    public bool IsIgnoredToken(string? token) => _ignored.Contains(VoiceExtractKey.Normalize(token ?? ""));

    /// <summary>Active characters listing <paramref name="token"/> explicitly.</summary>
    public IReadOnlyList<GameVoiceCharacterHit> ByToken(string token)
    {
        var normalized = VoiceExtractKey.Normalize(token ?? "");
        return Hits(_byToken.GetValueOrDefault(normalized), ItemCategory.Token, normalized);
    }

    /// <summary>Active characters listing <paramref name="npcId"/>.</summary>
    public IReadOnlyList<GameVoiceCharacterHit> ByNpcId(uint npcId) =>
        Hits(_byNpcId.GetValueOrDefault(npcId), ItemCategory.NpcId, npcId.ToString(CultureInfo.InvariantCulture));

    /// <summary>Active characters with the plain name <paramref name="name"/> (normalized here). Generic names never hit.</summary>
    public IReadOnlyList<GameVoiceCharacterHit> ByName(string name)
    {
        var normalized = VoiceExtractKey.Normalize(name ?? "");
        return Hits(_byName.GetValueOrDefault(normalized), ItemCategory.Name, normalized);
    }

    /// <summary>
    /// Context names of active characters with <paramref name="normalizedName"/> whose language is empty
    /// or <paramref name="language"/> (<c>DE|EN|FR|JA</c>). Entries without a condition never appear.
    /// </summary>
    public IReadOnlyList<GameVoiceContextNameHit> ContextNamesFor(string normalizedName, string language)
    {
        if (!_contextByName.TryGetValue(normalizedName ?? "", out var list)) return Array.Empty<GameVoiceContextNameHit>();
        var lang = (language ?? "").ToUpperInvariant();
        return list
            .Where(e => e.ContextName.Language.Length == 0 || string.Equals(e.ContextName.Language, lang, StringComparison.OrdinalIgnoreCase))
            .Select(e => new GameVoiceContextNameHit(e.Character, e.ContextName,
                _unusable.Contains(Key(ItemCategory.ContextName, e.Character.Id, e.ContextName.MatchKey()))))
            .ToList();
    }

    /// <summary>Explicit tokens of the character that are not ignored and not in a conflict.</summary>
    public IReadOnlyList<string> UsableTokensOf(string characterId) =>
        Find(characterId) is { IsActive: true } c
            ? c.Tokens.Select(t => t.Value)
                .Where(t => !_ignored.Contains(t) && !_unusable.Contains(Key(ItemCategory.Token, c.Id, t))).ToList()
            : Array.Empty<string>();

    /// <summary>Npc ids of the character that are not in a conflict.</summary>
    public IReadOnlyList<uint> UsableNpcIdsOf(string characterId) =>
        Find(characterId) is { IsActive: true } c
            ? c.NpcIds.Select(i => i.Value)
                .Where(i => !_unusable.Contains(Key(ItemCategory.NpcId, c.Id, i.ToString(CultureInfo.InvariantCulture)))).ToList()
            : Array.Empty<uint>();

    /// <summary>Plain names of the character that are neither generic nor in a conflict.</summary>
    public IReadOnlyList<string> UsableNamesOf(string characterId) =>
        Find(characterId) is { IsActive: true } c
            ? c.Names.Select(n => n.Value).Where(n =>
            {
                var normalized = VoiceExtractKey.Normalize(n);
                return normalized.Length > 0 && !_generic.Contains(normalized)
                       && !_unusable.Contains(Key(ItemCategory.Name, c.Id, normalized));
            }).ToList()
            : Array.Empty<string>();

    private IReadOnlyList<GameVoiceCharacterHit> Hits(List<GameVoiceCharacter>? characters, ItemCategory category, string itemKey) =>
        characters == null
            ? Array.Empty<GameVoiceCharacterHit>()
            : characters.Select(c => new GameVoiceCharacterHit(c, _unusable.Contains(Key(category, c.Id, itemKey)))).ToList();

    private static void AddTo<TKey>(Dictionary<TKey, List<GameVoiceCharacter>> map, TKey key, GameVoiceCharacter c) where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<GameVoiceCharacter>();
        if (!list.Contains(c)) list.Add(c);
    }

    private static ItemCategory CategoryOf(GameVoiceCharacterConflictKind kind) => kind switch
    {
        GameVoiceCharacterConflictKind.TokenInTwo => ItemCategory.Token,
        GameVoiceCharacterConflictKind.NpcIdInTwo => ItemCategory.NpcId,
        GameVoiceCharacterConflictKind.NameInTwo or GameVoiceCharacterConflictKind.GenericName => ItemCategory.Name,
        GameVoiceCharacterConflictKind.ContextNameWithoutCondition or GameVoiceCharacterConflictKind.ContextNameOverlap => ItemCategory.ContextName,
        _ => ItemCategory.Character,
    };

    private static string Key(ItemCategory category, string characterId, string itemKey) => $"{category}\n{characterId}\n{itemKey}";
}
