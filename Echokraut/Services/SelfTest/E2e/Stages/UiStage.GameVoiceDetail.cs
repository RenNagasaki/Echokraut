using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.Localization;

namespace Echokraut.Services.SelfTest.E2e.Stages;

public sealed partial class UiStage
{
    /// <summary>Texts that exist only on the game-voice character detail's tabs 1-5 (labels and list placeholders).</summary>
    private static readonly string[] OtherTabTexts =
    [
        "Search NPC name", "No NPC ids.", "New name", "No names.", "Search token, text or owner", "No tokens.",
        "Quest ids (comma-separated)", "No context names.",
        "Voice-actor splits per dub language: the first patch of each new actor, e.g. 06100.",
    ];

    private static readonly string[] FirstTabTexts = ["Display name", "Comment"];

    /// <summary>How long the detail's background lookups may take (the first one builds the text index).</summary>
    internal static readonly TimeSpan DetailLookupWait = TimeSpan.FromSeconds(90);

    internal const string OpenFirstGameVoiceDetailStep = Echokraut.Windows.Native.NativeGameVoiceCharactersWindow.OpenFirstDetailStep;

    /// <summary>
    /// Part <c>gv-detail-first-tab</c>, before <c>sweep</c> so it is the detail's first open in a run without
    /// <c>game-voice</c>. With the game-voice opt-in on (the lookups fill the other tabs' lists, which is when the
    /// developer saw it), the first tab at the first open must show the same texts as after switching away and back,
    /// none of the other tabs' labels, and its own labels (the other tabs overlapped it until 2026-12-06).
    /// </summary>
    private async Task<SelfTestResult> GvDetailFirstTabAsync(E2eContext ctx, CancellationToken ct)
    {
        const string list = OwnedWindowIds.GameVoiceCharacters;
        const string detail = OwnedWindowIds.GameVoiceCharacterDetail;
        E2eGameVoiceGeneration.EnableOptIn(ctx, _config);
        try
        {
            if (await _ui.OpenAsync(list, ct).ConfigureAwait(false) is { } openError) return SelfTestResult.Fail(openError);
            if (await _ui.StepAsync(list, OpenFirstGameVoiceDetailStep, ct).ConfigureAwait(false) is { } stepError)
                return SelfTestResult.Fail($"{OpenFirstGameVoiceDetailStep}: {stepError}");
            if (await SettledStateAsync(detail, s => s.IsOpen).ConfigureAwait(false) is not { IsOpen: true })
                return SelfTestResult.Fail($"{OpenFirstGameVoiceDetailStep} did not open {detail}.");
            var effectivePrefix = Loc.S("Effective tokens: {0}").Split("{0}")[0];
            var effectiveNone = Loc.S("Effective tokens: none");
            var first = await _ui.WaitForAsync(detail,
                s => s.Texts.Any(t => t.Text == effectiveNone || t.Text.StartsWith(effectivePrefix, StringComparison.Ordinal)),
                DetailLookupWait, ct).ConfigureAwait(false);
            if (first == null) return SelfTestResult.Fail($"the detail showed no effective tokens within {DetailLookupWait.TotalSeconds:0} s.");
            await _ui.SettleAsync(ct).ConfigureAwait(false);
            var firstTexts = (await _ui.StateAsync(detail).ConfigureAwait(false))?.Texts.Select(t => t.Text).ToList() ?? [];

            await _ui.StepAsync(detail, "tab:npc-ids", ct).ConfigureAwait(false);
            await _ui.StepAsync(detail, "tab:character", ct).ConfigureAwait(false);
            await _ui.SettleAsync(ct).ConfigureAwait(false);
            var againTexts = (await _ui.StateAsync(detail).ConfigureAwait(false))?.Texts.Select(t => t.Text).ToList() ?? [];
            return FirstTabResult(firstTexts, againTexts);
        }
        finally
        {
            if (E2eOptions.Restore(ctx.State, _config, E2eGameVoiceGeneration.Options).Count > 0)
            {
                _config.Save();
                ctx.Save();
            }
        }
    }

    private static SelfTestResult FirstTabResult(IReadOnlyList<string> first, IReadOnlyList<string> again)
    {
        static string Quote(IEnumerable<string> texts) => string.Join(", ", texts.Select(t => $"'{t}'"));
        var remaining = again.ToList();
        var extra = new List<string>();
        foreach (var text in first)
            if (!remaining.Remove(text)) extra.Add(text);
        var foreign = OtherTabTexts.Select(Loc.S).Where(first.Contains).Union(extra.Distinct()).ToList();
        if (foreign.Count > 0)
            return SelfTestResult.Fail($"At the first open the detail shows texts of other tabs on its first tab: {Quote(foreign)}.");
        var own = FirstTabTexts.Select(Loc.S).ToList();
        var missing = own.Where(t => !first.Contains(t)).ToList();
        return missing.Count > 0
            ? SelfTestResult.Fail($"At the first open the detail does not show its first tab: {Quote(missing)} missing.")
            : SelfTestResult.Pass($"The detail opened on its first tab with only that tab's texts ({Quote(own)}), " +
                                  $"{first.Count} text(s) as after switching tabs.");
    }
}
