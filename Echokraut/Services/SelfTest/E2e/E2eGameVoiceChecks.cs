using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Helper.Functional.GameVoice;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// Judgements of the game-voice parts (plan › B6), pure so they are unit-tested: which availability an engine's
/// <c>/health</c> implies, the repo export of the game-voice characters, the matching report and the voice-change suggestions
/// of the batch.
/// </summary>
public static class E2eGameVoiceChecks
{
    private static readonly JsonSerializerOptions ReadOpts = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Boundaries the voice-change detection must find in the German dub (measured 2026-11-15, research
    /// <c>docs/research/game-voice-actor-splits-de.md</c>): NPC (normalized) and the first patch of the new actor.
    /// </summary>
    public static readonly IReadOnlyList<(string Npc, string Patch)> ExpectedSplitsDe = [("yshtola", "06100"), ("hydaelyn", "06000")];

    /// <summary>NPCs the detection must not split (one actor throughout, the worst false gaps of the measurement).</summary>
    public static readonly IReadOnlyList<string> NoSplitDe = ["alphinaud", "thancred"];

    /// <summary>The availability a correct plugin derives from <c>/health inline_reference</c> (only an explicit true counts).</summary>
    public static GameVoiceAvailability ExpectedAvailability(bool? inlineReference) =>
        inlineReference == true ? GameVoiceAvailability.Available : GameVoiceAvailability.ServerUnsupported;

    /// <summary>
    /// The file "Export for the repo" wrote must be the format of <c>Resources/GameVoiceCharacters.json</c>: same
    /// top-level fields, version, ids unique and sorted, every resource character still in it, and
    /// <paramref name="token"/> listed by exactly one character, the one the part assigned it to
    /// (<paramref name="characterId"/>, or that id without the own-character prefix <c>u-</c>).
    /// </summary>
    public static (IReadOnlyList<string> Problems, string Detail) JudgeCharacterExport(string exportJson, string embeddedJson,
        string token, string characterId)
    {
        var problems = new List<string>();
        GameVoiceCharacterFile? export, embedded;
        try
        {
            export = JsonSerializer.Deserialize<GameVoiceCharacterFile>(exportJson, ReadOpts);
            embedded = JsonSerializer.Deserialize<GameVoiceCharacterFile>(embeddedJson, ReadOpts);
        }
        catch (JsonException ex)
        {
            return (["export is not valid JSON: " + ex.Message], "");
        }
        if (export?.Characters == null) return (["export has no characters list"], "");
        var embeddedCharacters = embedded?.Characters ?? new List<GameVoiceCharacterEntry>();

        var exportFields = TopLevelFields(exportJson);
        var embeddedFields = TopLevelFields(embeddedJson).Where(f => !f.StartsWith('_')).ToList();
        var missing = embeddedFields.Except(exportFields, StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0) problems.Add($"top-level field(s) missing: {string.Join(", ", missing)}");
        if (embedded != null && export.Version != embedded.Version)
            problems.Add($"version {export.Version}, resource has {embedded.Version}");

        var ids = export.Characters.Select(c => c.Id).ToList();
        var duplicates = ids.Where((id, i) => ids.IndexOf(id) != i).Distinct(StringComparer.Ordinal).ToList();
        if (duplicates.Count > 0) problems.Add($"id(s) twice: {string.Join(", ", duplicates.Take(5))}");
        if (!ids.SequenceEqual(ids.OrderBy(i => i, StringComparer.Ordinal), StringComparer.Ordinal))
            problems.Add("characters not sorted by id");
        var lost = embeddedCharacters.Select(c => c.Id).Except(ids, StringComparer.Ordinal).ToList();
        if (lost.Count > 0) problems.Add($"resource character(s) missing from the export: {string.Join(", ", lost.Take(5))}");

        var normalized = VoiceExtractKey.Normalize(token);
        var owners = export.Characters
            .Where(c => (c.Tokens ?? new List<string>()).Any(t => VoiceExtractKey.Normalize(t) == normalized))
            .Select(c => c.Id).ToList();
        var expected = new[] { characterId, StripUserPrefix(characterId) };
        if (owners.Count == 0) problems.Add($"assigned token {normalized} not in the export");
        else if (owners.Count > 1) problems.Add($"{normalized} exported in {owners.Count} characters: {string.Join(", ", owners)}");
        else if (!expected.Contains(owners[0], StringComparer.Ordinal))
            problems.Add($"{normalized} exported in {owners[0]}, assigned to {characterId}");

        return (problems, $"export {export.Characters.Count} characters (resource {embeddedCharacters.Count}), " +
                          $"{normalized} -> {(owners.Count == 0 ? "-" : string.Join("/", owners))}");
    }

    private static string StripUserPrefix(string id) =>
        id.StartsWith(GameVoiceCharacterId.UserPrefix, StringComparison.Ordinal) ? id[GameVoiceCharacterId.UserPrefix.Length..] : id;

    /// <summary><c>harvest/game_voice_unmatched_&lt;lang&gt;.json</c>: readable, the right language, entries complete.</summary>
    public static (IReadOnlyList<string> Problems, string Detail) JudgeUnmatchedReport(string? json, string langCode)
    {
        if (string.IsNullOrWhiteSpace(json)) return (["matching report missing or empty"], "");
        GameVoiceUnmatchedReport? report;
        try
        {
            report = JsonSerializer.Deserialize<GameVoiceUnmatchedReport>(json, ReadOpts);
        }
        catch (JsonException ex)
        {
            return (["matching report is not valid JSON: " + ex.Message], "");
        }
        if (report == null) return (["matching report is empty"], "");
        var problems = new List<string>();
        if (report.Version < 1) problems.Add($"report version {report.Version}");
        if (!string.Equals(report.Language, langCode, StringComparison.OrdinalIgnoreCase))
            problems.Add($"report language {report.Language}, expected {langCode}");
        var entries = report.Unmatched.Concat(report.Ambiguous).ToList();
        var broken = entries.Where(e => string.IsNullOrWhiteSpace(e.Token) || e.Clips <= 0).Select(e => e.Token).ToList();
        if (broken.Count > 0) problems.Add($"entries without token or clips: {broken.Count}");
        var sorted = report.Unmatched.Select(e => e.Clips).ToList();
        if (!sorted.SequenceEqual(sorted.OrderByDescending(c => c))) problems.Add("unmatched not sorted by clip count");
        return (problems, $"report {langCode}: {report.Unmatched.Count} unmatched, {report.Ambiguous.Count} ambiguous, " +
                          $"{report.SeenWithoutToken.Count} seen without token");
    }

    /// <summary>
    /// The batch's voice-change suggestions (a fragment in the game-voice characters format: one split per character
    /// and language) against the measured German boundaries: each of <see cref="ExpectedSplitsDe"/> present, none for
    /// <see cref="NoSplitDe"/>. A character is matched through its display name.
    /// </summary>
    public static (IReadOnlyList<string> Problems, string Detail) JudgeSplitSuggestions(string? json, string langCode)
    {
        if (string.IsNullOrWhiteSpace(json)) return (["suggestions file missing or empty"], "");
        GameVoiceCharacterFile? file;
        try
        {
            file = JsonSerializer.Deserialize<GameVoiceCharacterFile>(json, ReadOpts);
        }
        catch (JsonException ex)
        {
            return (["suggestions file is not valid JSON: " + ex.Message], "");
        }
        var entries = (file?.Characters ?? new List<GameVoiceCharacterEntry>())
            .SelectMany(c => (c.Splits ?? new List<GameVoiceCharacterSplit>()).Select(s => (Character: c, Split: s)))
            .Where(e => string.Equals(e.Split.Language, langCode, StringComparison.OrdinalIgnoreCase))
            .Select(e => (Npc: VoiceExtractKey.Normalize(e.Character.DisplayName), Patches: e.Split.BoundaryPatches ?? new List<string>()))
            .ToList();
        var problems = new List<string>();
        if (!string.Equals(langCode, "DE", StringComparison.OrdinalIgnoreCase))
            return (problems, $"{entries.Count} suggestion(s); expectations exist only for DE");
        foreach (var (npc, patch) in ExpectedSplitsDe)
            if (!entries.Any(e => e.Npc.Contains(npc, StringComparison.Ordinal) && e.Patches.Contains(patch)))
                problems.Add($"no {npc} boundary at {patch} ({Describe(entries, npc)})");
        foreach (var npc in NoSplitDe)
            if (entries.Where(e => e.Npc.Contains(npc, StringComparison.Ordinal)).ToList() is { Count: > 0 } wrong)
                problems.Add($"false boundary for {npc} at {string.Join("/", wrong.SelectMany(e => e.Patches))}");
        return (problems, $"{entries.Count} suggestion(s): " +
                          string.Join(", ", entries.Take(8).Select(e => $"{e.Npc} {string.Join("/", e.Patches)}")));
    }

    private static string Describe(IEnumerable<(string Npc, List<string> Patches)> entries, string npc)
    {
        var hits = entries.Where(e => e.Npc.Contains(npc, StringComparison.Ordinal)).SelectMany(e => e.Patches).ToList();
        return hits.Count == 0 ? "no entry" : "found " + string.Join("/", hits);
    }

    private static List<string> TopLevelFields(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                ? doc.RootElement.EnumerateObject().Select(p => p.Name).ToList()
                : new List<string>();
        }
        catch (JsonException)
        {
            return new List<string>();
        }
    }
}
