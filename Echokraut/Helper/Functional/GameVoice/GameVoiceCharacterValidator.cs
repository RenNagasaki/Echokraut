using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Echokraut.DataClasses;

namespace Echokraut.Helper.Functional.GameVoice;

/// <summary>
/// Checks the explicit data of the active game-voice characters (hidden and superseded ones are
/// skipped). Every error-level finding makes its items unusable for every involved character, so
/// a conflict means "no game voice", never "the first one wins". Derived token conflicts need game
/// data and are found by the reference service.
/// </summary>
public static class GameVoiceCharacterValidator
{
    public static IReadOnlyList<GameVoiceCharacterConflict> Validate(IReadOnlyList<GameVoiceCharacter> characters, IEnumerable<string> genericNames)
    {
        ArgumentNullException.ThrowIfNull(characters);
        var generic = new HashSet<string>((genericNames ?? Enumerable.Empty<string>()).Select(VoiceExtractKey.Normalize), StringComparer.Ordinal);
        var active = characters.Where(c => c.IsActive).ToList();
        var result = new List<GameVoiceCharacterConflict>();

        result.AddRange(InTwo(GameVoiceCharacterConflictKind.TokenInTwo, active,
            c => c.Tokens.Select(t => VoiceExtractKey.Normalize(t.Value))));
        result.AddRange(InTwo(GameVoiceCharacterConflictKind.NpcIdInTwo, active,
            c => c.NpcIds.Select(i => i.Value.ToString(CultureInfo.InvariantCulture))));
        result.AddRange(InTwo(GameVoiceCharacterConflictKind.NameInTwo, active,
            c => c.Names.Select(n => VoiceExtractKey.Normalize(n.Value)).Where(n => !generic.Contains(n))));

        foreach (var c in active)
            foreach (var name in c.Names.Select(n => VoiceExtractKey.Normalize(n.Value)).Where(generic.Contains).Distinct())
                result.Add(new GameVoiceCharacterConflict(GameVoiceCharacterConflictKind.GenericName,
                    new[] { new GameVoiceCharacterConflictItem(c.Id, name) }, name));

        foreach (var c in active)
            foreach (var cn in c.ContextNames.Select(x => x.Value).Where(x => !x.HasCondition))
                result.Add(new GameVoiceCharacterConflict(GameVoiceCharacterConflictKind.ContextNameWithoutCondition,
                    new[] { new GameVoiceCharacterConflictItem(c.Id, cn.MatchKey()) }, VoiceExtractKey.Normalize(cn.Name)));

        result.AddRange(ContextOverlaps(active));

        foreach (var c in active.Where(c => c.NpcIds.Count == 0 && c.Names.Count == 0 && c.Tokens.Count == 0 && c.ContextNames.Count == 0))
            result.Add(new GameVoiceCharacterConflict(GameVoiceCharacterConflictKind.EmptyCharacter,
                new[] { new GameVoiceCharacterConflictItem(c.Id, string.Empty) }, string.Empty));

        return result;
    }

    /// <summary>
    /// True when one line could satisfy both conditions: quest lists intersect (or one is empty) and the
    /// patch ranges <c>[fromPatch, toPatch)</c> intersect (empty bound = open).
    /// </summary>
    public static bool ConditionsOverlap(GameVoiceCharacterContextName a, GameVoiceCharacterContextName b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var questsOverlap = a.QuestIds.Count == 0 || b.QuestIds.Count == 0 || a.QuestIds.Intersect(b.QuestIds).Any();
        if (!questsOverlap) return false;
        var from = string.CompareOrdinal(a.FromPatch, b.FromPatch) >= 0 ? a.FromPatch : b.FromPatch;
        var to = a.ToPatch.Length == 0 ? b.ToPatch
            : b.ToPatch.Length == 0 ? a.ToPatch
            : string.CompareOrdinal(a.ToPatch, b.ToPatch) <= 0 ? a.ToPatch : b.ToPatch;
        return to.Length == 0 || string.CompareOrdinal(from, to) < 0;
    }

    /// <summary>True when both languages are equal or either is empty (= any).</summary>
    public static bool LanguagesOverlap(string a, string b) =>
        string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<GameVoiceCharacterConflict> InTwo(GameVoiceCharacterConflictKind kind,
        IReadOnlyList<GameVoiceCharacter> active, Func<GameVoiceCharacter, IEnumerable<string>> values)
    {
        var owners = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var c in active)
            foreach (var value in values(c).Where(v => v.Length > 0).Distinct())
            {
                if (!owners.TryGetValue(value, out var ids)) owners[value] = ids = new List<string>();
                if (!ids.Contains(c.Id)) ids.Add(c.Id);
            }
        return owners.Where(o => o.Value.Count > 1)
            .OrderBy(o => o.Key, StringComparer.Ordinal)
            .Select(o => new GameVoiceCharacterConflict(kind,
                o.Value.Select(id => new GameVoiceCharacterConflictItem(id, o.Key)).ToList(), o.Key));
    }

    private static IEnumerable<GameVoiceCharacterConflict> ContextOverlaps(IReadOnlyList<GameVoiceCharacter> active)
    {
        var entries = active
            .SelectMany(c => c.ContextNames.Select(x => (Character: c, ContextName: x.Value)))
            .Where(e => e.ContextName.HasCondition && VoiceExtractKey.Normalize(e.ContextName.Name).Length > 0)
            .ToList();
        for (var i = 0; i < entries.Count; i++)
            for (var j = i + 1; j < entries.Count; j++)
            {
                var (ca, a) = entries[i];
                var (cb, b) = entries[j];
                if (ca.Id == cb.Id) continue;
                var name = VoiceExtractKey.Normalize(a.Name);
                if (name != VoiceExtractKey.Normalize(b.Name)) continue;
                if (!LanguagesOverlap(a.Language, b.Language) || !ConditionsOverlap(a, b)) continue;
                yield return new GameVoiceCharacterConflict(GameVoiceCharacterConflictKind.ContextNameOverlap,
                    new[] { new GameVoiceCharacterConflictItem(ca.Id, a.MatchKey()), new GameVoiceCharacterConflictItem(cb.Id, b.MatchKey()) },
                    name);
            }
    }
}
