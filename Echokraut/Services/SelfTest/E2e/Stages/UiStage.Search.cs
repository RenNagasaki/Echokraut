using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Localization;
using Echokraut.Windows.E2eUi;

namespace Echokraut.Services.SelfTest.E2e.Stages;

/// <summary>
/// Part <c>search</c> (plan docs/plans/ingame-e2e.md › C4): typed into the two search fields as the keyboard does it.
/// Voices tab: a voice's name → the list counts exactly the voices whose name or note contains it and shows no other
/// name; a text nothing has → the empty-list line; cleared → every voice again. VCM: "<c>Echokraut Selftest 01</c>"
/// → exactly the ten seeded NPCs 010-019; cleared → back to the full count. Removes the list seed at the end.
/// </summary>
public sealed partial class UiStage
{
    internal const string NoMatch = "zzEkE2Enomatch";
    internal const string VcmTerm = "Echokraut Selftest 01";

    private async Task<SelfTestResult> SearchAsync(E2eContext ctx, CancellationToken ct)
    {
        if (_seed == null) return SelfTestResult.Skip("No list seed wired.");
        var problems = new List<string>();
        var done = new List<string>();
        try
        {
            if (_voiceKey() is not { Length: > 0 } voice) return SelfTestResult.Fail("no enabled voice for the seeded characters.");
            await EnsureSeededAsync(ctx, voice).ConfigureAwait(false);
            if (await VoiceSearchAsync(problems, ct).ConfigureAwait(false) is { } voices) done.Add(voices);
            if (await VcmSearchAsync(problems, ct).ConfigureAwait(false) is { } vcm) done.Add(vcm);
        }
        finally
        {
            await CloseAllAsync(ct).ConfigureAwait(false);
            var left = await RemoveSeedAsync(ctx).ConfigureAwait(false);
            if (left.Count > 0) problems.Add($"seed not removed: {string.Join(", ", left.Take(5))}{(left.Count > 5 ? " …" : "")}");
        }
        return problems.Count == 0
            ? SelfTestResult.Pass($"{string.Join("; ", done)}; seed removed.")
            : SelfTestResult.Fail($"{string.Join("; ", problems)} ({string.Join("; ", done)}).");
    }

    private async Task<string?> VoiceSearchAsync(List<string> problems, CancellationToken ct)
    {
        const string window = OwnedWindowIds.Config;
        var voices = _voices();
        var term = voices.Select(v => v.VoiceName).Where(n => n.Length >= 4).OrderBy(n => n, StringComparer.Ordinal).FirstOrDefault();
        if (term == null) { problems.Add("no voice to search for"); return null; }
        if (await _ui.OpenAsync(window, ct).ConfigureAwait(false) is { } openError) { problems.Add(openError); return null; }
        try
        {
            if (await _ui.StepAsync(window, VoicesTab, ct).ConfigureAwait(false) is { } tabError) { problems.Add($"{VoicesTab}: {tabError}"); return null; }
            return await WithGameVoiceCollapsedAsync(window, () => VoiceSearchTermsAsync(window, voices, term, problems, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            await _ui.CloseAsync(window, ct).ConfigureAwait(false);
        }
    }

    private async Task<string?> VoiceSearchTermsAsync(string window, IReadOnlyList<EchokrautVoice> voices, string term,
        List<string> problems, CancellationToken ct)
    {
        var all = (await ListAsync(window, VoicesList).ConfigureAwait(false))?.Max;

        var expected = E2eUiChecks.VoiceMatches(voices.Select(v => (v.VoiceName, v.Note)), term);
        var found = await TypeAndCountAsync(window, "voice-search", VoicesList, term, expected.Count, ct).ConfigureAwait(false);
        var shown = await _ui.StateAsync(window).ConfigureAwait(false);
        if (found.Error != null) problems.Add(found.Error);
        else if (found.Total != expected.Count) problems.Add($"voice search '{term}' counts {found.Total?.ToString(CultureInfo.InvariantCulture) ?? "?"}, {expected.Count} voices match");
        if (shown != null)
        {
            Seen(shown);
            var names = voices.Select(v => v.VoiceName).ToHashSet(StringComparer.Ordinal);
            var stray = shown.Texts.Select(t => t.Text).Where(names.Contains).Where(n => !expected.Contains(n)).Distinct().ToList();
            if (stray.Count > 0) problems.Add($"voice search '{term}' still shows {string.Join(", ", stray.Take(5))}");
        }

        await TypeAndCountAsync(window, "voice-search", VoicesList, NoMatch, 0, ct).ConfigureAwait(false);
        var empty = await _ui.StateAsync(window).ConfigureAwait(false);
        if (empty == null || !empty.Shows(Loc.S("No voices configured."))) problems.Add($"voice search '{NoMatch}' does not show the empty-list line");

        var cleared = await TypeAndCountAsync(window, "voice-search", VoicesList, "", all, ct).ConfigureAwait(false);
        if (cleared.Total != all) problems.Add($"voice search cleared counts {cleared.Total?.ToString(CultureInfo.InvariantCulture) ?? "?"} instead of {all?.ToString(CultureInfo.InvariantCulture) ?? "?"}");
        return $"voices '{term}' {found.Total?.ToString(CultureInfo.InvariantCulture) ?? "?"} of {all?.ToString(CultureInfo.InvariantCulture) ?? "?"}";
    }

    private async Task<string?> VcmSearchAsync(List<string> problems, CancellationToken ct)
    {
        const string window = OwnedWindowIds.VoiceClipManager;
        if (await _ui.OpenAsync(window, ct).ConfigureAwait(false) is { } openError) { problems.Add(openError); return null; }
        try
        {
            var all = E2eUiChecks.PageTotal((await PagesAsync(window, "npcs").ConfigureAwait(false))?.Selected);
            var found = await TypeAndCountAsync(window, "search", "npcs", VcmTerm, 10, ct).ConfigureAwait(false);
            if (found.Error != null) problems.Add(found.Error);
            else if (found.Total != 10) problems.Add($"VCM search '{VcmTerm}' counts {found.Total?.ToString(CultureInfo.InvariantCulture) ?? "?"} NPCs instead of the 10 seeded 010-019");
            var cleared = await TypeAndCountAsync(window, "search", "npcs", "", all, ct).ConfigureAwait(false);
            if (cleared.Total != all) problems.Add($"VCM search cleared counts {cleared.Total?.ToString(CultureInfo.InvariantCulture) ?? "?"} instead of {all?.ToString(CultureInfo.InvariantCulture) ?? "?"}");
            return $"VCM '{VcmTerm}' {found.Total?.ToString(CultureInfo.InvariantCulture) ?? "?"} of {all?.ToString(CultureInfo.InvariantCulture) ?? "?"}";
        }
        finally
        {
            await _ui.CloseAsync(window, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Types <paramref name="text"/> and reads the total of the control <paramref name="bar"/> once the rebuilt list
    /// settles on <paramref name="expected"/>: a list's row count, or a page bar's label total (the VCM writes its bar
    /// only after a progressive build). The last count after <see cref="ListWait"/> otherwise, so a wrong or stale list
    /// still fails with what it shows.
    /// </summary>
    internal async Task<(int? Total, string? Error)> TypeAndCountAsync(string window, string input, string bar, string text,
        int? expected, CancellationToken ct)
    {
        if (await _ui.StepAsync(window, E2eSweepSteps.TypeStep(input, text), ct).ConfigureAwait(false) is { } error)
            return (null, $"{window} type '{text}': {error}");
        var isList = (await _ui.ControlsAsync(window).ConfigureAwait(false))
            .Any(c => c.Kind == OwnedWindowControlKind.List && c.Name == bar);
        if (isList)
            return ((await ListAsync(window, bar, c => expected == null || c.Max == expected).ConfigureAwait(false))?.Max, null);
        var pages = await PagesAsync(window, bar, c => expected == null || E2eUiChecks.PageTotal(c.Selected) == expected).ConfigureAwait(false);
        return (E2eUiChecks.PageTotal(pages?.Selected), null);
    }
}
