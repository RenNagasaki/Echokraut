using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Helper.Functional.GameVoice;

namespace Echokraut.Services.SelfTest.E2e.Stages;

/// <summary>
/// Part <c>game-voice:seeds</c>: the effective tokens of the seed characters per client language (text index only,
/// no audio), each with its automatic English owner and clip count, and every name of the character resolved as a
/// live speaker (its first npc row). A seed without tokens, or a name that resolves to another character or other
/// tokens, fails: Yda and Lyse lines must share the tokens of <c>lyse</c>.
/// </summary>
public sealed partial class GameVoiceStage
{
    public const string SeedsPart = PartPrefix + "seeds";

    public static readonly IReadOnlyList<string> DefaultSeeds = ["lyse", "zenos", "nanamo"];

    public static readonly IReadOnlyList<ClientLanguage> AllSeedLanguages =
        [ClientLanguage.Japanese, ClientLanguage.English, ClientLanguage.German, ClientLanguage.French];

    /// <param name="NpcId">First ENpcResident row with that English name; 0 = none (the speaker is not resolved).</param>
    internal sealed record SeedSpeaker(string Name, uint NpcId, GameVoiceSpeakerResolution Resolution);

    private async Task<SelfTestResult> SeedsAsync(E2eContext ctx, CancellationToken ct)
    {
        var lines = new List<string>();
        var problems = new List<string>();
        foreach (var language in _seedLanguages)
        {
            var code = GameVoiceCharacterResolver.LanguageCode(language);
            var infos = (await _lookup.GetTokensAsync(language, ct).ConfigureAwait(false))
                .GroupBy(t => t.Token, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var id in _seeds)
            {
                if (_characters.Current.Find(id) is not { } character)
                {
                    problems.Add($"{code} {id}: no such game-voice character");
                    continue;
                }
                var tokens = await _lookup.TokensOfCharacterAsync(id, language, ct).ConfigureAwait(false);
                var speakers = new List<SeedSpeaker>();
                foreach (var name in character.Names.Select(n => n.Value))
                    speakers.Add(await SeedSpeakerAsync(name, language, ct).ConfigureAwait(false));
                var (line, found) = JudgeSeed(code, id, tokens, infos, speakers, character.Names.Select(n => n.Value).ToList());
                lines.Add(line);
                problems.AddRange(found);
            }
        }
        return FromProblems(problems, string.Join(" / ", lines));
    }

    private async Task<SeedSpeaker> SeedSpeakerAsync(string englishName, ClientLanguage language, CancellationToken ct)
    {
        var normalized = VoiceExtractKey.Normalize(englishName);
        var row = _lookup.SearchNpcs(englishName, ClientLanguage.English, 500)
            .Where(r => VoiceExtractKey.Normalize(r.EnglishName) == normalized)
            .OrderBy(r => r.NpcId)
            .FirstOrDefault();
        if (row == null) return new SeedSpeaker(englishName, 0, new GameVoiceSpeakerResolution(null, GameVoiceResolutionSource.None, []));
        var clientName = language == ClientLanguage.English
            ? row.Name
            : _lookup.SearchNpcs(row.NpcId.ToString(System.Globalization.CultureInfo.InvariantCulture), language, 50)
                  .FirstOrDefault(r => r.NpcId == row.NpcId)?.Name ?? englishName;
        var resolution = await _lookup.ResolveAsync(new GameVoiceSpeaker(0, clientName, row.NpcId, language), ct).ConfigureAwait(false);
        return new SeedSpeaker(englishName, row.NpcId, resolution);
    }

    private const int MaxCandidates = 10;
    private const int SampleChars = 44;

    /// <summary>
    /// One seed in one language: the report line and its problems (no token, no checkable name, a name resolving
    /// elsewhere). Without tokens the index tokens containing a name or a word of one are listed, to find the missing one.
    /// </summary>
    internal static (string Line, List<string> Problems) JudgeSeed(string languageCode, string characterId, IReadOnlyList<string> tokens,
        IReadOnlyDictionary<string, GameVoiceTokenInfo> infos, IReadOnlyList<SeedSpeaker> speakers, IReadOnlyList<string> names)
    {
        var sorted = tokens.OrderBy(t => t, StringComparer.Ordinal).ToList();
        var prefix = $"{languageCode} {characterId}";
        var problems = new List<string>();
        if (sorted.Count == 0) problems.Add($"{prefix}: no token; index tokens with its names: {Candidates(infos, names)}");
        if (speakers.All(s => s.NpcId == 0)) problems.Add($"{prefix}: no name has an npc row, its speakers are unchecked");

        var expected = $"{characterId} [{string.Join(", ", sorted)}]";
        foreach (var speaker in speakers.Where(s => s.NpcId != 0))
        {
            var got = speaker.Resolution.Tokens.OrderBy(t => t, StringComparer.Ordinal).ToList();
            if (speaker.Resolution.CharacterId != characterId || !got.SequenceEqual(sorted, StringComparer.Ordinal))
                problems.Add($"{prefix}: {speaker.Name} resolved {Describe(speaker.Resolution)}, expected {expected}");
        }

        var tokenText = string.Join(", ", sorted.Select(t => infos.TryGetValue(t, out var info)
            ? $"{t} ({info.AutoOwnerEnglishName ?? "-"}, {info.ClipCount} clips)"
            : $"{t} (-, 0 clips)"));
        var speakerText = string.Join(", ", speakers.Select(s => s.NpcId == 0
            ? $"{s.Name} (no npc row)"
            : $"{s.Name} {s.NpcId} -> {s.Resolution.Source}{(s.Resolution.CharacterId == null ? "" : " " + s.Resolution.CharacterId)}"));
        return ($"{prefix} [{tokenText}]; {speakerText}", problems);
    }

    private static string Candidates(IReadOnlyDictionary<string, GameVoiceTokenInfo> infos, IReadOnlyList<string> names)
    {
        var parts = names
            .SelectMany(n => n.Split(' ', StringSplitOptions.RemoveEmptyEntries).Append(n))
            .Select(VoiceExtractKey.Normalize)
            .Where(p => p.Length >= 3)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var hits = infos.Values
            .Where(i => parts.Any(p => i.Token.Contains(p, StringComparison.Ordinal)))
            .OrderBy(i => i.Token, StringComparer.Ordinal)
            .Take(MaxCandidates)
            .Select(Candidate)
            .ToList();
        return hits.Count == 0 ? "none" : string.Join(", ", hits);
    }

    private static string Candidate(GameVoiceTokenInfo info)
    {
        var owner = info.ExplicitOwnerId != null ? $"explicit {info.ExplicitOwnerId}"
            : info.DerivedOwnerId != null ? $"derived {info.DerivedOwnerId}"
            : info.AutoOwnerEnglishName != null ? $"auto {info.AutoOwnerEnglishName}"
            : "no owner";
        var flags = (info.Ignored ? ", ignored" : "") + (info.Conflict is { } kind ? $", conflict {kind}" : "");
        var sample = info.SampleTexts.FirstOrDefault() ?? "";
        if (sample.Length > SampleChars) sample = sample[..SampleChars] + "...";
        return $"{info.Token} ({owner}{flags}, {info.ClipCount} clips, '{sample}')";
    }
}
