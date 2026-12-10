using System;
using System.Collections.Generic;
using System.Linq;
using Echokraut.DataClasses;

namespace Echokraut.Helper.Functional.GameVoice;

/// <summary>
/// Builds the merged, validated <see cref="GameVoiceCharacterSet"/> from a base file (remote or
/// embedded, the caller picks) and the local edits. Pure; the inputs are not changed.
/// </summary>
public static class GameVoiceCharacterMerge
{
    public static GameVoiceCharacterSet Build(GameVoiceCharacterFile? baseFile, GameVoiceCharacterEditsFile? edits)
    {
        var baseEntries = DistinctById(baseFile?.Characters);
        var e = (edits ?? new GameVoiceCharacterEditsFile()).Clone();
        var deltas = new Dictionary<string, GameVoiceCharacterDelta>(StringComparer.Ordinal);
        foreach (var d in e.Characters.Where(d => !string.IsNullOrEmpty(d.Id))) deltas.TryAdd(d.Id, d);

        var genericNames = MergeList(
            (baseFile?.GenericNames ?? new List<string>()).Select(n => n?.Trim() ?? ""),
            e.AddGenericNames.Select(n => n?.Trim() ?? ""), e.RemoveGenericNames, VoiceExtractKey.Normalize);
        var ignoredTokens = MergeList(
            (baseFile?.IgnoredTokens ?? new List<GameVoiceCharacterIgnoredToken>()).Select(t => VoiceExtractKey.Normalize(t?.Token ?? "")),
            e.AddIgnoredTokens.Select(t => VoiceExtractKey.Normalize(t ?? "")), e.RemoveIgnoredTokens.Select(t => VoiceExtractKey.Normalize(t ?? "")),
            t => t);

        var characters = new List<GameVoiceCharacter>();
        foreach (var entry in baseEntries)
            characters.Add(Apply(entry, deltas.GetValueOrDefault(entry.Id), GameVoiceCharacterOrigin.Base));

        var baseIds = new HashSet<string>(baseEntries.Select(b => b.Id), StringComparer.Ordinal);
        foreach (var delta in deltas.Values.Where(d => !baseIds.Contains(d.Id)))
        {
            var origin = !delta.Created ? GameVoiceCharacterOrigin.BaseRemoved
                : baseEntries.Any(b => IsContainedIn(delta, b)) ? GameVoiceCharacterOrigin.SupersededByBase
                : GameVoiceCharacterOrigin.Own;
            characters.Add(Apply(null, delta, origin));
        }

        var conflicts = GameVoiceCharacterValidator.Validate(characters, genericNames.Select(g => g.Value));
        return new GameVoiceCharacterSet(characters, ignoredTokens, genericNames, conflicts);
    }

    /// <summary>
    /// True when the own character <paramref name="own"/> has at least one name, npc id or token and all
    /// its names, npc ids, tokens, context names and splits are in <paramref name="baseEntry"/>.
    /// A context-only own character is never contained.
    /// </summary>
    public static bool IsContainedIn(GameVoiceCharacterDelta own, GameVoiceCharacterEntry baseEntry)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(baseEntry);
        var add = own.Add ?? new GameVoiceCharacterItems();
        if (add.Names.Count == 0 && add.NpcIds.Count == 0 && add.Tokens.Count == 0) return false;

        var baseNames = new HashSet<string>(baseEntry.Names.Select(VoiceExtractKey.Normalize), StringComparer.Ordinal);
        var baseTokens = new HashSet<string>(baseEntry.Tokens.Select(VoiceExtractKey.Normalize), StringComparer.Ordinal);
        var baseContext = new HashSet<string>(baseEntry.ContextNames.Select(c => c.MatchKey()), StringComparer.Ordinal);
        return add.Names.All(n => baseNames.Contains(VoiceExtractKey.Normalize(n)))
               && add.NpcIds.All(baseEntry.NpcIds.Contains)
               && add.Tokens.All(t => baseTokens.Contains(VoiceExtractKey.Normalize(t)))
               && add.ContextNames.All(c => baseContext.Contains(c.MatchKey()))
               && (own.Splits ?? new List<GameVoiceCharacterSplit>()).All(s => SplitContained(s, baseEntry.Splits));
    }

    private static bool SplitContained(GameVoiceCharacterSplit split, List<GameVoiceCharacterSplit> baseSplits)
    {
        var match = baseSplits.FirstOrDefault(b => string.Equals(b.Language, split.Language, StringComparison.OrdinalIgnoreCase));
        if (split.BoundaryPatches.Count == 0) return match == null || match.BoundaryPatches.Count == 0;
        return match != null && match.BoundaryPatches.SequenceEqual(split.BoundaryPatches, StringComparer.Ordinal);
    }

    private static GameVoiceCharacter Apply(GameVoiceCharacterEntry? entry, GameVoiceCharacterDelta? delta, GameVoiceCharacterOrigin origin)
    {
        var add = delta?.Add ?? new GameVoiceCharacterItems();
        var remove = delta?.Remove ?? new GameVoiceCharacterItems();

        return new GameVoiceCharacter
        {
            Id = entry?.Id ?? delta!.Id,
            DisplayName = delta?.DisplayName ?? entry?.DisplayName ?? delta!.Id,
            Origin = origin,
            Deleted = delta?.Deleted ?? false,
            Disabled = delta?.Disabled ?? entry?.Disabled ?? false,
            Comment = delta?.Comment ?? entry?.Comment ?? string.Empty,
            HasDelta = delta != null,
            NpcIds = MergeItems(entry?.NpcIds.Where(i => i != 0) ?? Enumerable.Empty<uint>(), add.NpcIds.Where(i => i != 0), remove.NpcIds,
                i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Names = MergeItems(Clean(entry?.Names), Clean(add.Names), remove.Names, VoiceExtractKey.Normalize),
            Tokens = MergeItems((entry?.Tokens ?? new List<string>()).Select(VoiceExtractKey.Normalize).Where(t => t.Length > 0),
                add.Tokens.Select(VoiceExtractKey.Normalize).Where(t => t.Length > 0), remove.Tokens.Select(VoiceExtractKey.Normalize), t => t),
            ContextNames = MergeItems((entry?.ContextNames ?? new List<GameVoiceCharacterContextName>()).Select(c => c.Clone()),
                add.ContextNames.Select(c => c.Clone()), remove.ContextNames, c => c.MatchKey()),
            Splits = MergeSplits(entry?.Splits, delta?.Splits),
        };
    }

    private static IEnumerable<string> Clean(IEnumerable<string>? names) =>
        (names ?? Enumerable.Empty<string>()).Select(n => n?.Trim() ?? "").Where(n => VoiceExtractKey.Normalize(n).Length > 0);

    private static IReadOnlyList<GameVoiceCharacterItem<T>> MergeItems<T>(IEnumerable<T> baseItems, IEnumerable<T> added,
        IEnumerable<T> removed, Func<T, string> key)
    {
        var removedKeys = new HashSet<string>(removed.Select(key), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<GameVoiceCharacterItem<T>>();
        foreach (var item in baseItems)
            if (!removedKeys.Contains(key(item)) && seen.Add(key(item)))
                result.Add(new GameVoiceCharacterItem<T>(item, GameVoiceItemOrigin.Base));
        foreach (var item in added)
            if (seen.Add(key(item)))
                result.Add(new GameVoiceCharacterItem<T>(item, GameVoiceItemOrigin.Own));
        return result;
    }

    private static IReadOnlyList<GameVoiceCharacterItem<string>> MergeList(IEnumerable<string> baseItems, IEnumerable<string> added,
        IEnumerable<string> removed, Func<string, string> key) =>
        MergeItems(baseItems.Where(v => key(v).Length > 0), added.Where(v => key(v).Length > 0), removed.Select(r => r ?? ""), key);

    private static IReadOnlyList<GameVoiceCharacterItem<GameVoiceCharacterSplit>> MergeSplits(
        List<GameVoiceCharacterSplit>? baseSplits, List<GameVoiceCharacterSplit>? deltaSplits)
    {
        var result = new List<GameVoiceCharacterItem<GameVoiceCharacterSplit>>();
        var overridden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in deltaSplits ?? new List<GameVoiceCharacterSplit>())
        {
            if (!overridden.Add(s.Language)) continue;
            if (s.BoundaryPatches.Count > 0)
                result.Add(new GameVoiceCharacterItem<GameVoiceCharacterSplit>(s.Clone(), GameVoiceItemOrigin.Own));
        }
        foreach (var s in baseSplits ?? new List<GameVoiceCharacterSplit>())
            if (s.BoundaryPatches.Count > 0 && overridden.Add(s.Language))
                result.Insert(0, new GameVoiceCharacterItem<GameVoiceCharacterSplit>(s.Clone(), GameVoiceItemOrigin.Base));
        return result.OrderBy(s => s.Value.Language, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<GameVoiceCharacterEntry> DistinctById(List<GameVoiceCharacterEntry>? entries)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return (entries ?? new List<GameVoiceCharacterEntry>())
            .Where(e => e != null && !string.IsNullOrEmpty(e.Id) && seen.Add(e.Id))
            .Select(Normalize)
            .ToList();
    }

    private static GameVoiceCharacterEntry Normalize(GameVoiceCharacterEntry e) => new()
    {
        Id = e.Id,
        DisplayName = e.DisplayName ?? string.Empty,
        NpcIds = e.NpcIds ?? new List<uint>(),
        Names = e.Names ?? new List<string>(),
        Tokens = e.Tokens ?? new List<string>(),
        ContextNames = (e.ContextNames ?? new List<GameVoiceCharacterContextName>()).Where(c => c != null).Select(c => c.Clone()).ToList(),
        Splits = (e.Splits ?? new List<GameVoiceCharacterSplit>()).Where(s => s != null).Select(s => s.Clone()).ToList(),
        Disabled = e.Disabled,
        Comment = e.Comment ?? string.Empty,
    };
}
