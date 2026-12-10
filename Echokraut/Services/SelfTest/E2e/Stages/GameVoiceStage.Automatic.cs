using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Helper.Functional.GameVoice;
using Echokraut.Windows.E2eUi;

namespace Echokraut.Services.SelfTest.E2e.Stages;

/// <summary>
/// Part <c>game-voice:automatic-list</c>: a speaker whose tokens only its English name owns is listed in the characters
/// window; "Take over" makes it one own character that resolves the same tokens by name, and the automatic row goes.
/// Then the taken-over character's token pick list: only unassigned tokens by default, every token with "Show all
/// tokens", judged by the list totals (a recycled list shows only some rows) against the raw token fields.
/// </summary>
public sealed partial class GameVoiceStage
{
    public const string AutomaticListPart = PartPrefix + "automatic-list";

    /// <summary>How many automatic speakers are asked for their resolution before the part gives up looking.</summary>
    private const int AutomaticCandidates = 20;

    private async Task<SelfTestResult> AutomaticListAsync(E2eContext ctx, CancellationToken ct)
    {
        var ui = _ui!;
        var language = _lines.Language;
        GameVoiceAutomaticSpeaker? speaker = null;
        foreach (var candidate in (await _lookup.GetAutomaticSpeakersAsync(language, ct).ConfigureAwait(false)).Take(AutomaticCandidates))
        {
            var resolution = await _lookup.ResolveAsync(Speaker(candidate.Name), ct).ConfigureAwait(false);
            if (resolution.Source != GameVoiceResolutionSource.Automatic) continue;
            speaker = candidate;
            break;
        }
        if (speaker == null) return SelfTestResult.Skip($"No speaker of the {language} text index resolves automatically by its name.");

        var problems = new List<string>();
        var details = new List<string>();
        var ownBefore = OwnIds();
        try
        {
            if (await ui.OpenAsync(OwnedWindowIds.GameVoiceCharacters, ct).ConfigureAwait(false) is { } openError)
                return SelfTestResult.Fail(openError);
            await ui.StepAsync(OwnedWindowIds.GameVoiceCharacters, E2eSweepSteps.TypeStep("search", speaker.EnglishName), ct).ConfigureAwait(false);
            if (await ui.WaitForAsync(OwnedWindowIds.GameVoiceCharacters, w => w.Shows(speaker.Name), ui.Wait, ct).ConfigureAwait(false) == null)
                problems.Add($"searching '{speaker.EnglishName}' shows no row '{speaker.Name}'");

            if (await ui.StepAsync(OwnedWindowIds.GameVoiceCharacters, OwnedWindowActions.GameVoiceCharacterTakeOver(speaker.Owner), ct)
                    .ConfigureAwait(false) is { } takeOverError)
                return FromProblems([.. problems, "take over: " + takeOverError], speaker.EnglishName);
            await WaitUntilAsync(() => OwnIds().Except(ownBefore).Any(), _resolveWait, _poll, ct).ConfigureAwait(false);
            var created = OwnIds().Except(ownBefore).ToList();
            if (created.Count != 1) return FromProblems([.. problems, $"take over created {created.Count} own character(s), expected 1"], speaker.EnglishName);
            var id = created[0];
            if (!Carries(_characters.Current.Find(id)!, speaker.EnglishName)) problems.Add($"{id} does not carry the name '{speaker.EnglishName}'");

            var expected = speaker.Tokens.OrderBy(t => t, StringComparer.Ordinal).ToList();
            // The take over carries the speaker's npc ids too: by id (checked first) or by name, both are that character.
            bool SameTokens(GameVoiceSpeakerResolution r) =>
                r.CharacterId == id && r.Source is GameVoiceResolutionSource.NpcId or GameVoiceResolutionSource.Name
                && r.Tokens.OrderBy(t => t, StringComparer.Ordinal).SequenceEqual(expected, StringComparer.Ordinal);
            var after = await WaitForResolutionAsync(Speaker(speaker.Name), SameTokens, ct).ConfigureAwait(false);
            if (!SameTokens(after)) problems.Add($"after the take over {speaker.Name} resolved {Describe(after)}, expected NpcId or Name {id} [{string.Join(", ", expected)}]");
            details.Add($"{speaker.Name} [{string.Join(", ", expected)}] taken over as {id}: {Describe(after)}");

            var stillListed = (await _lookup.GetAutomaticSpeakersAsync(language, ct).ConfigureAwait(false)).Any(a => a.Owner == speaker.Owner);
            if (stillListed) problems.Add($"{speaker.Owner} is still an automatic speaker after the take over");

            if (await ui.WaitForAsync(OwnedWindowIds.GameVoiceCharacterDetail, w => w.IsOpen, ui.Wait, ct).ConfigureAwait(false) == null)
                problems.Add("the take over opened no detail window");
            else details.Add(await TokenFilterAsync(ui, language, expected[0], problems, ct).ConfigureAwait(false));
        }
        finally
        {
            await ui.CloseAsync(OwnedWindowIds.GameVoiceCharacterDetail, ct).ConfigureAwait(false);
            await ui.CloseAsync(OwnedWindowIds.GameVoiceCharacters, ct).ConfigureAwait(false);
        }
        return FromProblems(problems, string.Join(", ", details));
    }

    private HashSet<string> OwnIds() =>
        _characters.Current.Characters.Where(c => c.Origin == GameVoiceCharacterOrigin.Own).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>The open detail's Tokens tab: list totals with the filter on and off, then the taken-over token searched.</summary>
    private async Task<string> TokenFilterAsync(E2eUiDriver ui, Dalamud.Game.ClientLanguage language, string token, List<string> problems,
        CancellationToken ct)
    {
        const string detail = OwnedWindowIds.GameVoiceCharacterDetail;
        await ui.StepAsync(detail, "tab:tokens", ct).ConfigureAwait(false);
        var infos = await _lookup.GetTokensAsync(language, ct).ConfigureAwait(false);
        var unassigned = infos.Count(i => i.ExplicitOwnerId == null && i.DerivedOwnerId == null && i.AutoOwnerEnglishName == null
                                          && !i.Ignored && i.Conflict == null);

        // The rebuilt list may take a few frames: poll until the total is the wanted one (any row for null).
        async Task<int?> Total(int? want)
        {
            var deadline = DateTime.UtcNow + ui.Wait;
            while (true)
            {
                var last = (await ui.ControlsAsync(detail).ConfigureAwait(false)).FirstOrDefault(c => c.Name == "token-pick")?.Max;
                if ((want == null ? last > 0 : last == want) || DateTime.UtcNow >= deadline) return last;
                await Task.Delay(_poll, ct).ConfigureAwait(false);
            }
        }
        void Expect(string what, int? got, int want)
        {
            if (got != want) problems.Add($"token pick list {what}: {got?.ToString(CultureInfo.InvariantCulture) ?? "?"} rows, expected {want}");
        }

        Expect("unassigned only", await Total(unassigned).ConfigureAwait(false), unassigned);
        await ui.StepAsync(detail, OwnedWindowActions.GameVoiceTokenShowAll(true), ct).ConfigureAwait(false);
        Expect("with 'Show all tokens'", await Total(infos.Count).ConfigureAwait(false), infos.Count);
        await ui.StepAsync(detail, E2eSweepSteps.TypeStep("token-search", token), ct).ConfigureAwait(false);
        var shownAll = await Total(null).ConfigureAwait(false);
        await ui.StepAsync(detail, OwnedWindowActions.GameVoiceTokenShowAll(false), ct).ConfigureAwait(false);
        var shownFiltered = await Total(0).ConfigureAwait(false);
        if (shownAll is not > 0) problems.Add($"searching '{token}' with 'Show all tokens' lists no row");
        Expect($"searching '{token}' unassigned only", shownFiltered, 0);
        return $"token pick list {unassigned} unassigned of {infos.Count}, '{token}' {shownAll?.ToString(CultureInfo.InvariantCulture) ?? "?"} with all, " +
               $"{shownFiltered?.ToString(CultureInfo.InvariantCulture) ?? "?"} unassigned only";
    }
}
