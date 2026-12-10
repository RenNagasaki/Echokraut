using System;
using System.Collections.Generic;
using System.Linq;
using Echokraut.DataClasses;

namespace Echokraut.Helper.Functional.GameVoice;

/// <summary>
/// Decides which speaker tokens belong to whom (plan game-voice-reference §2.2, §3, F2 and plan
/// game-voice-characters "Resolution"): <b>the same NPC only</b>. A token has at most one effective owner:
/// <list type="number">
/// <item>Ignored tokens belong to nobody.</item>
/// <item>A token listed explicitly by a game-voice character belongs to that character
///   (<c>character:&lt;id&gt;</c>) and is excluded from automatic ownership.</item>
/// <item>Otherwise <see cref="VoiceExtractKey.Resolve"/> (exact full or first name, no prefix
///   match) gives the English owner. If the resolved NPC ids carry more than one distinct full name
///   (a first name shared by different characters) the token is ambiguous and owned by nobody.</item>
/// <item>A token whose English owner is a derived name of exactly one character belongs to that
///   character; derived into several characters it is a <see cref="GameVoiceCharacterConflictKind.TokenInTwo"/>
///   conflict and owned by nobody.</item>
/// </list>
/// Two views are kept: English owner -> tokens (derivation and automatic resolution) and token ->
/// effective owner (<see cref="OwnerOf"/>). English owners are normalized English full names.
/// </summary>
public sealed class GameVoiceSpeakerMap
{
    private readonly Dictionary<string, List<string>> _tokensByEnglishOwner;
    private readonly Dictionary<string, string> _englishOwnerByToken;
    private readonly Dictionary<string, string> _ownerByToken;
    private readonly Dictionary<string, string> _derivedOwnerByToken;
    private readonly Dictionary<string, List<string>> _derivedTokensByCharacter;
    // Longer full name -> owner whose token is its first name ("estinienwyrmblood" -> "estinien").
    private readonly Dictionary<string, string> _sameNpcNames;

    private GameVoiceSpeakerMap(
        Dictionary<string, List<string>> tokensByEnglishOwner,
        Dictionary<string, string> sameNpcNames,
        Dictionary<string, string> ownerByToken,
        Dictionary<string, string> derivedOwnerByToken,
        Dictionary<string, List<string>> derivedTokensByCharacter,
        HashSet<string> ignored, HashSet<string> ambiguous, HashSet<string> conflicts)
    {
        _tokensByEnglishOwner = tokensByEnglishOwner;
        _sameNpcNames = sameNpcNames;
        _ownerByToken = ownerByToken;
        _derivedOwnerByToken = derivedOwnerByToken;
        _derivedTokensByCharacter = derivedTokensByCharacter;
        _englishOwnerByToken = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (owner, tokens) in tokensByEnglishOwner)
            foreach (var t in tokens) _englishOwnerByToken[t] = owner;
        IgnoredTokens = ignored;
        AmbiguousTokens = ambiguous;
        ConflictTokens = conflicts;
    }

    public static readonly GameVoiceSpeakerMap Empty = Build(Array.Empty<string>(), new Dictionary<uint, string>(),
        new Dictionary<string, string>(), Array.Empty<(string, string)>(), Array.Empty<string>());

    /// <summary>Tokens that are nobody's game voice on purpose (ignored list).</summary>
    public IReadOnlySet<string> IgnoredTokens { get; }

    /// <summary>Tokens whose name match hit several different full names (shared first name) - owned by nobody.</summary>
    public IReadOnlySet<string> AmbiguousTokens { get; }

    /// <summary>Tokens listed explicitly by several characters or derived into several characters - owned by nobody.</summary>
    public IReadOnlySet<string> ConflictTokens { get; }

    /// <summary>
    /// Effective owner of <paramref name="token"/>: <c>character:&lt;id&gt;</c> for an explicit or derived
    /// token, else the normalized English full name owning it automatically; null when nobody owns it.
    /// </summary>
    public string? OwnerOf(string token) =>
        _ownerByToken.TryGetValue(VoiceExtractKey.Normalize(token ?? ""), out var owner) ? owner : null;

    /// <summary>Normalized English full name owning <paramref name="token"/> automatically (also when it is derived into a character).</summary>
    public string? EnglishOwnerOf(string token) =>
        _englishOwnerByToken.TryGetValue(VoiceExtractKey.Normalize(token ?? ""), out var owner) ? owner : null;

    /// <summary>The single character <paramref name="token"/> is derived into, or null.</summary>
    public string? DerivedOwnerOf(string token) =>
        _derivedOwnerByToken.TryGetValue(VoiceExtractKey.Normalize(token ?? ""), out var id) ? id : null;

    /// <summary>Tokens derived into <paramref name="characterId"/> (through the English names of its ids and names), without conflicts.</summary>
    public IReadOnlyList<string> DerivedTokensOf(string characterId) =>
        _derivedTokensByCharacter.TryGetValue(characterId ?? "", out var tokens) ? tokens : Array.Empty<string>();

    /// <param name="tokens">Speaker tokens to assign (from <see cref="GameVoiceTextIndex.Tokens"/>).</param>
    /// <param name="englishNpcNames">ENpcResident row id -> English singular name.</param>
    /// <param name="explicitOwners">Usable explicit token -> character id (<see cref="GameVoiceCharacterSet.ExplicitTokenOwners"/>).</param>
    /// <param name="derivedNames">(English name, character id): the English names a character's npc ids and names stand for.</param>
    /// <param name="ignored">Ignored tokens.</param>
    /// <param name="explicitConflicts">Tokens listed explicitly by several characters: owned by nobody, not automatic either.</param>
    public static GameVoiceSpeakerMap Build(
        IEnumerable<string> tokens,
        IReadOnlyDictionary<uint, string> englishNpcNames,
        IReadOnlyDictionary<string, string> explicitOwners,
        IEnumerable<(string EnglishName, string CharacterId)> derivedNames,
        IEnumerable<string> ignored,
        IEnumerable<string>? explicitConflicts = null)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(englishNpcNames);
        ArgumentNullException.ThrowIfNull(explicitOwners);
        ArgumentNullException.ThrowIfNull(derivedNames);
        ArgumentNullException.ThrowIfNull(ignored);

        var ignoredSet = new HashSet<string>(ignored.Select(t => VoiceExtractKey.Normalize(t ?? "")), StringComparer.Ordinal);
        var conflicts = new HashSet<string>(
            (explicitConflicts ?? Enumerable.Empty<string>()).Select(t => VoiceExtractKey.Normalize(t ?? "")).Where(t => !ignoredSet.Contains(t)),
            StringComparer.Ordinal);
        var nameIndex = BuildNameIndex(englishNpcNames);
        var byEnglishOwner = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var ownerByToken = new Dictionary<string, string>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        var sameNpcNames = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var raw in tokens)
        {
            var token = VoiceExtractKey.Normalize(raw ?? "");
            if (token.Length == 0 || ignoredSet.Contains(token) || conflicts.Contains(token)) continue;
            if (explicitOwners.TryGetValue(token, out var explicitId))
            {
                ownerByToken[token] = GameVoiceCharacter.OwnerKeyOf(explicitId);
                continue;
            }
            var owner = ResolveOwner(token, nameIndex, englishNpcNames, out var isAmbiguous, out var longer);
            if (isAmbiguous) ambiguous.Add(token);
            if (owner == null) continue;
            if (longer != null)
                foreach (var name in longer) sameNpcNames.TryAdd(name, owner);
            if (!byEnglishOwner.TryGetValue(owner, out var list))
                byEnglishOwner[owner] = list = new List<string>();
            if (!list.Contains(token)) list.Add(token);
            ownerByToken[token] = owner;
        }

        // English owner -> characters it is derived into; a longer name of the same NPC counts for its owner.
        var charactersByEnglishOwner = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var (englishName, characterId) in derivedNames)
        {
            var normalized = VoiceExtractKey.Normalize(englishName ?? "");
            if (normalized.Length == 0 || string.IsNullOrEmpty(characterId)) continue;
            foreach (var owner in new[] { normalized, sameNpcNames.GetValueOrDefault(normalized) })
            {
                if (owner == null || !byEnglishOwner.ContainsKey(owner)) continue;
                if (!charactersByEnglishOwner.TryGetValue(owner, out var set))
                    charactersByEnglishOwner[owner] = set = new SortedSet<string>(StringComparer.Ordinal);
                set.Add(characterId);
            }
        }

        var derivedOwnerByToken = new Dictionary<string, string>(StringComparer.Ordinal);
        var derivedByCharacter = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (owner, ownedTokens) in byEnglishOwner)
        {
            if (!charactersByEnglishOwner.TryGetValue(owner, out var characters)) continue;
            foreach (var token in ownedTokens)
            {
                if (characters.Count > 1)
                {
                    conflicts.Add(token);
                    ownerByToken.Remove(token);
                    continue;
                }
                var id = characters.Min!;
                derivedOwnerByToken[token] = id;
                ownerByToken[token] = GameVoiceCharacter.OwnerKeyOf(id);
                if (!derivedByCharacter.TryGetValue(id, out var list)) derivedByCharacter[id] = list = new List<string>();
                list.Add(token);
            }
        }

        return new GameVoiceSpeakerMap(byEnglishOwner, sameNpcNames, ownerByToken, derivedOwnerByToken, derivedByCharacter,
            ignoredSet, ambiguous, conflicts);
    }

    /// <summary>
    /// Tokens owned automatically by any of <paramref name="englishFullNames"/> (raw names, normalized
    /// here): step 5 of the resolution. Explicit, ignored and conflicting tokens never appear.
    /// </summary>
    public IReadOnlyList<string> TokensFor(IEnumerable<string> englishFullNames)
    {
        var result = new List<string>();
        foreach (var name in englishFullNames ?? Enumerable.Empty<string>())
        {
            var normalized = VoiceExtractKey.Normalize(name ?? "");
            foreach (var owner in new[] { normalized, _sameNpcNames.GetValueOrDefault(normalized) })
            {
                if (owner == null || !_tokensByEnglishOwner.TryGetValue(owner, out var tokens)) continue;
                foreach (var t in tokens)
                    if (!ConflictTokens.Contains(t) && !result.Contains(t)) result.Add(t);
            }
        }
        return result;
    }

    private static Dictionary<string, List<uint>> BuildNameIndex(IReadOnlyDictionary<uint, string> englishNpcNames)
    {
        // VoiceExtractKey's index takes the harvest's multi-language shape; feed it English only.
        var shaped = new Dictionary<uint, Dictionary<string, string>>();
        foreach (var (id, name) in englishNpcNames)
            shaped[id] = new Dictionary<string, string> { ["en"] = name ?? "" };
        return VoiceExtractKey.BuildNormalizedNameIndex(shaped);
    }

    private static string? ResolveOwner(string token, Dictionary<string, List<uint>> nameIndex,
        IReadOnlyDictionary<uint, string> englishNpcNames, out bool ambiguous, out List<string>? longerNames)
    {
        ambiguous = false;
        longerNames = null;
        var ids = VoiceExtractKey.Resolve(token, nameIndex);
        if (ids == null) return null;
        var fullNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (!englishNpcNames.TryGetValue(id, out var name)) continue;
            var full = VoiceExtractKey.Normalize(name ?? "");
            if (full.Length > 0) fullNames.Add(full);
        }
        if (fullNames.Count == 0) return null;
        // The token IS one of the full names ("ESTINIEN" = "Estinien"): that NPC owns it, and the
        // longer names that only add a surname ("Estinien Wyrmblood") are the same NPC written out
        // in full (user call 2026-11-15) — they speak with it too. Live finding: Estinien had no
        // game voice because both names made the token "ambiguous".
        var normalizedToken = VoiceExtractKey.Normalize(token);
        if (fullNames.Contains(normalizedToken))
        {
            longerNames = fullNames.Where(n => n != normalizedToken).ToList();
            return normalizedToken;
        }
        if (fullNames.Count == 1) return fullNames.First();
        ambiguous = true; // shared first name, no exact full name → nobody owns it
        return null;
    }
}
