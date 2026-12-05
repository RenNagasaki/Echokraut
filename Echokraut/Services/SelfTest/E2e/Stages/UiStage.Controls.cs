using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Windows.E2eUi;

namespace Echokraut.Services.SelfTest.E2e.Stages;

/// <summary>
/// Parts <c>controls</c> and <c>lists</c> (plan docs/plans/ingame-e2e.md › C1). <c>controls</c>: every dropdown whose
/// pick has no lasting effect picked entry by entry and put back, every config slider moved to min, max and the
/// middle and put back (user decision 2026-11-26: sliders may change the E2E config if the original comes back; the
/// original is in <c>touchedOptions</c> first, so <c>cleanup</c> restores it after a crash). <c>lists</c>: 100+ rows
/// seeded (<see cref="E2eListSeed"/>), the Voices list scrolled to its end and back, every page bar walked to its last
/// page and back, the VCM quest-type filter judged on the seeded split, the seed removed again.
/// </summary>
public sealed partial class UiStage
{
    /// <summary>The config sliders and the option each one writes (value / 100).</summary>
    private (string Name, string Option, Func<float> Get)[] ConfigSliders =>
    [
        ("global-volume", nameof(Configuration.GlobalVolume), () => _config.GlobalVolume),
        ("dialogue-3d", nameof(Configuration.Voice3DAudibleRange), () => _config.Voice3DAudibleRange),
        ("chat-3d", nameof(Configuration.Voice3DAudibleRange), () => _config.Voice3DAudibleRange),
        ("bubbles-3d", nameof(Configuration.Voice3DAudibleRange), () => _config.Voice3DAudibleRange),
    ];

    /// <summary>Windows with dropdowns the controls part picks in.</summary>
    private static readonly string[] PickWindows = [OwnedWindowIds.VoiceClipManager, OwnedWindowIds.GameDataTools];

    /// <summary>At most this many entries per dropdown are picked (the first ones, then the original again).</summary>
    internal const int MaxPicks = 8;

    private async Task<SelfTestResult> ControlsAsync(E2eContext ctx, CancellationToken ct)
    {
        var problems = new List<string>();
        var picks = 0;
        var slides = 0;
        async Task Run()
        {
            foreach (var window in PickWindows) picks += await PickAllAsync(window, problems, ct).ConfigureAwait(false);
            slides = await SlideAllAsync(ctx, problems, ct).ConfigureAwait(false);
        }
        var frames = await MeasuredAsync(ctx, "ui-controls", Run, problems).ConfigureAwait(false);
        if (picks == 0) problems.Add("no dropdown offered a pick");
        if (slides == 0) problems.Add("no slider offered");
        return problems.Count == 0
            ? SelfTestResult.Pass($"{picks} picks in {PickWindows.Length} windows, {slides} slider moves, every original back; frames {frames}.")
            : SelfTestResult.Fail($"{string.Join("; ", problems)} (frames {frames}).");
    }

    private async Task<int> PickAllAsync(string window, List<string> problems, CancellationToken ct)
    {
        if (await _ui.OpenAsync(window, ct).ConfigureAwait(false) is { } openError) { problems.Add(openError); return 0; }
        // The package-language dropdown sits in a section that starts collapsed: its label is invisible until expanded.
        if (window == OwnedWindowIds.GameDataTools)
            await _ui.StepAsync(window, Windows.Native.NativeGameDataToolsWindow.ImportExportToggleStep, ct).ConfigureAwait(false);
        var done = 0;
        foreach (var control in (await _ui.ControlsAsync(window).ConfigureAwait(false)).Where(c => c.Kind == OwnedWindowControlKind.Pick))
        {
            var original = control.Options.ToList().IndexOf(control.Selected ?? "");
            if (original < 0) { problems.Add($"{window} {control.Name}: selected '{control.Selected}' is no option"); continue; }
            // A dropdown scrolled out of its list shows no label to begin with: then only what it holds is judged.
            var visible = (await _ui.StateAsync(window).ConfigureAwait(false))?.Shows(control.Selected ?? "") == true;
            var order = Enumerable.Range(0, Math.Min(control.Options.Count, MaxPicks)).Where(i => i != original).Append(original);
            foreach (var index in order)
            {
                var label = control.Options[index];
                if (await _ui.StepAsync(window, E2eSweepSteps.PickStep(control.Name, index), ct).ConfigureAwait(false) is { } error)
                {
                    problems.Add($"{window} {control.Name} pick '{label}': {error}");
                    break;
                }
                done++;
                var state = await _ui.StateAsync(window).ConfigureAwait(false);
                if (state is not { IsOpen: true }) { problems.Add($"{window} closed after picking '{label}' in {control.Name}"); return done; }
                Seen(state);
                var after = (await _ui.ControlsAsync(window).ConfigureAwait(false)).FirstOrDefault(c => c.Name == control.Name && c.Kind == control.Kind);
                if (E2eUiChecks.PickProblem(after?.Selected, label, !visible || state.Shows(label)) is { } problem)
                    problems.Add($"{window} {control.Name}: {problem}");
            }
        }
        await _ui.CloseAsync(window, ct).ConfigureAwait(false);
        return done;
    }

    private async Task<int> SlideAllAsync(E2eContext ctx, List<string> problems, CancellationToken ct)
    {
        if (await _ui.OpenAsync(OwnedWindowIds.Config, ct).ConfigureAwait(false) is { } openError) { problems.Add(openError); return 0; }
        var controls = (await _ui.ControlsAsync(OwnedWindowIds.Config).ConfigureAwait(false))
            .Where(c => c.Kind == OwnedWindowControlKind.Slider).ToDictionary(c => c.Name);
        foreach (var (_, option, _) in ConfigSliders.DistinctBy(s => s.Option))
            E2eOptions.Set(ctx.State, _config, option, typeof(Configuration).GetProperty(option)!.GetValue(_config));
        ctx.Save();

        var moves = 0;
        try
        {
            foreach (var (name, option, get) in ConfigSliders)
            {
                if (!controls.TryGetValue(name, out var slider)) { problems.Add($"slider {name} not offered"); continue; }
                var original = slider.Value;
                if (E2eUiChecks.SliderProblem(slider.Value, slider.Value, get()) is { } openProblem)
                    problems.Add($"{name} at open: {openProblem}");
                foreach (var target in E2eUiChecks.SliderTargets(slider.Min, slider.Max, original))
                {
                    if (await _ui.StepAsync(OwnedWindowIds.Config, E2eSweepSteps.SlideStep(name, target), ct).ConfigureAwait(false) is { } error)
                    {
                        problems.Add($"{name} -> {target}: {error}");
                        break;
                    }
                    moves++;
                    var now = (await _ui.ControlsAsync(OwnedWindowIds.Config).ConfigureAwait(false)).FirstOrDefault(c => c.Name == name);
                    if (now == null) { problems.Add($"config window lost {name} after moving it to {target}"); break; }
                    if (E2eUiChecks.SliderProblem(target, now.Value, get()) is { } problem) problems.Add($"{name} -> {target}: {problem}");
                }
            }

            // The three 3D sliders write one option: moved in one, the others show it after a reopen.
            const int shared = 42;
            if (await _ui.StepAsync(OwnedWindowIds.Config, E2eSweepSteps.SlideStep("dialogue-3d", shared), ct).ConfigureAwait(false) == null)
            {
                moves++;
                await _ui.CloseAsync(OwnedWindowIds.Config, ct).ConfigureAwait(false);
                await _ui.OpenAsync(OwnedWindowIds.Config, ct).ConfigureAwait(false);
                foreach (var c in (await _ui.ControlsAsync(OwnedWindowIds.Config).ConfigureAwait(false)).Where(c => c.Name.EndsWith("-3d", StringComparison.Ordinal)))
                    if (c.Value != shared) problems.Add($"{c.Name} shows {c.Value} after reopen, the shared 3D range is {shared}");
            }
        }
        finally
        {
            E2eOptions.Restore(ctx.State, _config, ConfigSliders.Select(s => s.Option).Distinct());
            _config.Save();
            ctx.Save();
            await _ui.CloseAsync(OwnedWindowIds.Config, ct).ConfigureAwait(false);
        }

        // Back to the originals, and the reopened window shows them.
        await _ui.OpenAsync(OwnedWindowIds.Config, ct).ConfigureAwait(false);
        foreach (var c in (await _ui.ControlsAsync(OwnedWindowIds.Config).ConfigureAwait(false)).Where(c => c.Kind == OwnedWindowControlKind.Slider))
            if (ConfigSliders.FirstOrDefault(s => s.Name == c.Name) is { Get: { } get } && E2eUiChecks.SliderProblem(c.Value, c.Value, get()) is { } problem)
                problems.Add($"{c.Name} after restore: {problem}");
        await _ui.CloseAsync(OwnedWindowIds.Config, ct).ConfigureAwait(false);
        return moves;
    }

    // ── lists with 100+ rows ───────────────────────────────────────────────

    /// <summary>The Voices tab: its tab step, its list control and the least rows it must count.</summary>
    internal const string VoicesTab = "tab:voices";
    internal const string VoicesList = "voices";
    internal const int VoicesAtLeast = 101;
    private const string GameVoiceTitle = "Game voice reference";

    /// <summary>Where each page bar lives: window, the step that shows its list, and the least rows it must count.</summary>
    private (string Window, string? Tab, string Bar, int AtLeast)[] PagedLists =>
    [
        (OwnedWindowIds.Config, "tab:phonetics", "phonetics", E2eListSeed.Phonetics),
        (OwnedWindowIds.VoiceClipManager, "tab:npcs", "npcs", E2eListSeed.Characters),
    ];

    private async Task<SelfTestResult> ListsAsync(E2eContext ctx, CancellationToken ct)
    {
        if (_seed == null) return SelfTestResult.Skip("No list seed wired.");
        if (_voiceKey() is not { Length: > 0 } voice) return SelfTestResult.Fail("no enabled voice for the seeded characters.");
        var problems = new List<string>();
        var walked = new List<string>();
        try
        {
            await EnsureSeededAsync(ctx, voice).ConfigureAwait(false);
            // One frame window per list, so a freeze names the list that caused it.
            string? voices = null;
            var voiceFrames = await MeasuredAsync(ctx, $"ui-lists:{VoicesList}",
                async () => voices = await VoiceListWalkAsync(OwnedWindowIds.Config, VoicesTab, VoicesAtLeast, problems, ct).ConfigureAwait(false),
                problems, VoicesList).ConfigureAwait(false);
            if (voices != null) walked.Add($"{voices}, frames {voiceFrames}");
            foreach (var (window, tab, bar, atLeast) in PagedLists)
            {
                string? summary = null;
                var frames = await MeasuredAsync(ctx, $"ui-lists:{bar}",
                    async () => summary = await WalkPagesAsync(window, tab, bar, atLeast, problems, ct).ConfigureAwait(false),
                    problems, bar).ConfigureAwait(false);
                if (summary != null) walked.Add($"{summary}, frames {frames}");
            }
            var filterFrames = await MeasuredAsync(ctx, "ui-lists:quest-filter", () => QuestFilterAsync(problems, ct), problems, "quest filter").ConfigureAwait(false);
            walked.Add($"quest filter frames {filterFrames}");
        }
        finally
        {
            await CloseAllAsync(ct).ConfigureAwait(false);
        }
        // The seed stays for the part search, which removes it.
        return problems.Count == 0
            ? SelfTestResult.Pass($"{string.Join("; ", walked)}.")
            : SelfTestResult.Fail($"{string.Join("; ", problems)} ({string.Join("; ", walked)}).");
    }

    /// <summary>
    /// Part <c>reopen-lists</c>: every seeded list closed and opened again, then only the tab a user clicks to see it (none
    /// for the VCM, which opens on its list) — the list must show its rows without a search or page change.
    /// </summary>
    private async Task<SelfTestResult> ReopenListsAsync(E2eContext ctx, CancellationToken ct)
    {
        if (_seed == null) return SelfTestResult.Skip("No list seed wired.");
        if (_voiceKey() is not { Length: > 0 } voice) return SelfTestResult.Fail("no enabled voice for the seeded characters.");
        await EnsureSeededAsync(ctx, voice).ConfigureAwait(false);
        (string Window, string? Tab, string Bar, int AtLeast, bool IsList)[] lists =
        [
            (OwnedWindowIds.Config, VoicesTab, VoicesList, VoicesAtLeast, true),
            (OwnedWindowIds.Config, "tab:phonetics", "phonetics", E2eListSeed.Phonetics, false),
            (OwnedWindowIds.VoiceClipManager, null, "npcs", E2eListSeed.Characters, false),
        ];
        var problems = new List<string>();
        var seen = new List<string>();
        foreach (var (window, tab, bar, atLeast, isList) in lists)
        {
            await CloseAllAsync(ct).ConfigureAwait(false);
            // Opened and closed once before, so this open is a reopen of the same window object.
            if (await _ui.OpenAsync(window, ct).ConfigureAwait(false) is { } openError) { problems.Add(openError); continue; }
            if (tab != null && await _ui.StepAsync(window, tab, ct).ConfigureAwait(false) is { } tabError) { problems.Add($"{tab}: {tabError}"); continue; }
            if (isList)
            {
                var rows = await WithGameVoiceCollapsedAsync(window, async () => (await ListAsync(window, bar).ConfigureAwait(false))?.Max, ct).ConfigureAwait(false);
                if (rows == null || rows < atLeast)
                    problems.Add($"{bar} after reopening the window shows {(rows is > 0 ? $"{rows} rows" : "no rows")}, it has at least {atLeast}");
                seen.Add($"{bar} {rows?.ToString(CultureInfo.InvariantCulture) ?? "?"} rows");
            }
            else
            {
                var label = (await PagesAsync(window, bar).ConfigureAwait(false))?.Selected;
                var total = E2eUiChecks.PageTotal(label);
                if (total == null || total < atLeast)
                    problems.Add($"{bar} after reopening the window shows {(string.IsNullOrEmpty(label) ? "no rows" : $"'{label}'")}, it has at least {atLeast}");
                seen.Add($"{bar} '{label}'");
            }
            await _ui.CloseAsync(window, ct).ConfigureAwait(false);
        }
        return problems.Count == 0
            ? SelfTestResult.Pass($"Reopened, every list shows its rows: {string.Join(", ", seen)}.")
            : SelfTestResult.Fail(string.Join("; ", problems) + ".");
    }

    public const string SeedMark = "ui-seed";

    /// <summary>Seeds once per run (mark <see cref="SeedMark"/>; a restarted stage finds it seeded).</summary>
    private async Task EnsureSeededAsync(E2eContext ctx, string voice)
    {
        if (ctx.State.Marks.ContainsKey(SeedMark)) return;
        ctx.State.Marks[SeedMark] = "seeding";
        ctx.Save();
        // Off the framework thread: 230 clip rows and 110 corrections are seconds of DB work (froze a frame for 2 s).
        var language = _language();
        await Task.Run(() => _seed!.Seed(ctx, language, voice)).ConfigureAwait(false);
        ctx.State.Marks[SeedMark] = "seeded";
        ctx.Save();
    }

    private async Task<IReadOnlyList<string>> RemoveSeedAsync(E2eContext ctx)
    {
        IReadOnlyList<string> left = [];
        await Task.Run(() => left = _seed!.Remove(ctx)).ConfigureAwait(false);
        if (left.Count == 0) ctx.State.Marks.Remove(SeedMark);
        ctx.Save();
        return left;
    }

    /// <summary>Next until the last page (label must move each time and end at the total), then previous back to page one.</summary>
    private async Task<string?> WalkPagesAsync(string window, string? tab, string bar, int atLeast, List<string> problems, CancellationToken ct)
    {
        if (await _ui.OpenAsync(window, ct).ConfigureAwait(false) is { } openError) { problems.Add(openError); return null; }
        try
        {
            if (tab != null && await _ui.StepAsync(window, tab, ct).ConfigureAwait(false) is { } tabError) { problems.Add($"{window} {tab}: {tabError}"); return null; }
            var start = await PagesAsync(window, bar).ConfigureAwait(false);
            if (start == null) { problems.Add($"{window} has no page bar {bar}"); return null; }
            var labels = new List<string?> { start.Selected };
            var current = start;
            for (var i = 0; i < 50 && current.Value < current.Max; i++)
            {
                if (await _ui.StepAsync(window, $"page:{bar}:next", ct).ConfigureAwait(false) is { } error) { problems.Add($"{bar} next: {error}"); break; }
                var page = current.Value;
                current = await PagesAsync(window, bar, c => c.Value != page).ConfigureAwait(false) ?? current;
                labels.Add(current.Selected);
            }
            var back = current;
            for (var i = 0; i < 50 && back.Value > 0; i++)
            {
                if (await _ui.StepAsync(window, $"page:{bar}:prev", ct).ConfigureAwait(false) is { } error) { problems.Add($"{bar} prev: {error}"); break; }
                var page = back.Value;
                back = await PagesAsync(window, bar, c => c.Value != page).ConfigureAwait(false) ?? back;
            }
            if (E2eUiChecks.PageWalkProblem(labels, current.Value, current.Max, back.Value, atLeast) is { } problem)
                problems.Add($"{bar}: {problem}");
            return $"{bar} {current.Max + 1} pages ({labels.LastOrDefault()})";
        }
        finally
        {
            await _ui.CloseAsync(window, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Recycled list scrolled to its end (the last name shown, the first one gone) and back to row 0, with the
    /// game-voice section folded so the list is visible. Expected names: <c>_voices()</c> in the list's order.
    /// </summary>
    internal async Task<string?> VoiceListWalkAsync(string window, string? tab, int atLeast, List<string> problems, CancellationToken ct)
    {
        if (await _ui.OpenAsync(window, ct).ConfigureAwait(false) is { } openError) { problems.Add(openError); return null; }
        try
        {
            if (tab != null && await _ui.StepAsync(window, tab, ct).ConfigureAwait(false) is { } tabError) { problems.Add($"{window} {tab}: {tabError}"); return null; }
            return await WithGameVoiceCollapsedAsync(window, () => WalkVoiceListAsync(window, atLeast, problems, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            await _ui.CloseAsync(window, ct).ConfigureAwait(false);
        }
    }

    private async Task<string?> WalkVoiceListAsync(string window, int atLeast, List<string> problems, CancellationToken ct)
    {
        const string list = VoicesList;
        if (await ListAsync(window, list).ConfigureAwait(false) == null) { problems.Add($"{window} has no list {list}"); return null; }
        var names = _voices().Select(v => v.VoiceName).OrderBy(n => n).ToList();
        if (names.Count == 0) { problems.Add("no voice to expect in the list"); return null; }

        if (await _ui.StepAsync(window, E2eSweepSteps.ListEndStep(list), ct).ConfigureAwait(false) is { } endError) { problems.Add($"{list} end: {endError}"); return null; }
        var end = await ListAsync(window, list, c => c.Max > 0 && c.Min == Math.Max(0, c.Max - c.Value)).ConfigureAwait(false);
        var atEnd = await _ui.StateAsync(window).ConfigureAwait(false);
        if (end == null || atEnd == null) { problems.Add($"{list} lost after scrolling to the end"); return null; }
        Seen(atEnd);

        if (await _ui.StepAsync(window, E2eSweepSteps.ListStartStep(list), ct).ConfigureAwait(false) is { } startError) { problems.Add($"{list} start: {startError}"); return null; }
        var back = await ListAsync(window, list, c => c.Min == 0).ConfigureAwait(false);
        if (back == null) { problems.Add($"{list} lost after scrolling back"); return null; }

        var (first, last) = (names[0], names[^1]);
        if (E2eUiChecks.ListScrollProblem(end.Max, atLeast, end.Min, end.Value, back.Min,
                E2eUiChecks.ShowsName(atEnd.Texts, last), E2eUiChecks.ShowsName(atEnd.Texts, first)) is { } problem)
            problems.Add($"{list} (first '{first}', last '{last}'): {problem}");
        return $"{list} {end.Max.ToString(CultureInfo.InvariantCulture)} rows, end at row {end.Min.ToString(CultureInfo.InvariantCulture)} ({end.Value.ToString(CultureInfo.InvariantCulture)} visible)";
    }

    /// <summary>
    /// Runs <paramref name="body"/> with the Voices tab's game-voice section folded (expanded, it hides the voice list)
    /// and expands it again afterwards when it was expanded. The window must be open on the Voices tab.
    /// </summary>
    private async Task<T> WithGameVoiceCollapsedAsync<T>(string window, Func<Task<T>> body, CancellationToken ct)
    {
        var state = await _ui.StateAsync(window).ConfigureAwait(false);
        var folded = state != null && Header(state, ExpandedMark, GameVoiceTitle) != null
            && await _ui.StepAsync(window, Windows.Native.NativeConfigWindow.GameVoiceToggleStep, ct).ConfigureAwait(false) == null;
        try
        {
            return await body().ConfigureAwait(false);
        }
        finally
        {
            if (folded) await _ui.StepAsync(window, Windows.Native.NativeConfigWindow.GameVoiceToggleStep, ct).ConfigureAwait(false);
        }
    }

    private static readonly TimeSpan ListWait = TimeSpan.FromSeconds(8);

    /// <summary>Upper bound on settle rounds per wait, so a condition that never holds ends on a clock that does not move.</summary>
    internal const int MaxSettleAttempts = 600;

    /// <summary>
    /// The page bar once its label shows a count: a list builds in the window's next updates, and the bar writes its
    /// label only in its own <c>Update</c>. Null when the bar does not exist.
    /// </summary>
    private Task<OwnedWindowControl?> PagesAsync(string window, string bar, Func<OwnedWindowControl, bool>? until = null) =>
        SettledControlAsync(window, bar, OwnedWindowControlKind.Pages,
            c => E2eUiChecks.PageTotal(c.Selected) != null && (until == null || until(c)));

    /// <summary>
    /// The list control once <paramref name="until"/> holds (default: it has rows; the Voices list builds on its first
    /// view). The last read after <see cref="ListWait"/> otherwise; null when the list does not exist.
    /// </summary>
    private Task<OwnedWindowControl?> ListAsync(string window, string list, Func<OwnedWindowControl, bool>? until = null) =>
        SettledControlAsync(window, list, OwnedWindowControlKind.List, until ?? (c => c.Max > 0));

    private async Task<OwnedWindowControl?> SettledControlAsync(string window, string name, OwnedWindowControlKind kind,
        Func<OwnedWindowControl, bool> done)
    {
        OwnedWindowControl? last = null;
        var deadline = _time.GetUtcNow() + ListWait;
        var attempts = 0;
        do
        {
            await _ui.SettleAsync(CancellationToken.None).ConfigureAwait(false);
            last = (await _ui.ControlsAsync(window).ConfigureAwait(false)).FirstOrDefault(c => c.Kind == kind && c.Name == name);
            if (last != null && done(last)) return last;
        } while (++attempts < MaxSettleAttempts && _time.GetUtcNow() < deadline);
        return last;
    }

    /// <summary>VCM quest-type filter on the seed: each seeded type shows at least its seeded NPCs and fewer than "All".</summary>
    private async Task QuestFilterAsync(List<string> problems, CancellationToken ct)
    {
        const string window = OwnedWindowIds.VoiceClipManager;
        if (await _ui.OpenAsync(window, ct).ConfigureAwait(false) is { } openError) { problems.Add(openError); return; }
        try
        {
            var pick = (await _ui.ControlsAsync(window).ConfigureAwait(false)).FirstOrDefault(c => c.Kind == OwnedWindowControlKind.Pick && c.Name == "quest-type");
            if (pick == null) { problems.Add("VCM quest-type dropdown not offered"); return; }
            var all = E2eUiChecks.PageTotal((await PagesAsync(window, "npcs").ConfigureAwait(false))?.Selected);
            (QuestType Type, string Label)[] seeded =
            [
                (QuestType.MSQ, Localization.Loc.S("Main Scenario")),
                (QuestType.SideQuest, Localization.Loc.S("Side Quest")),
            ];
            foreach (var (type, label) in seeded)
            {
                var index = pick.Options.ToList().IndexOf(label);
                if (index < 0) { problems.Add($"quest-type has no '{label}'"); continue; }
                await _ui.StepAsync(window, E2eSweepSteps.PickStep("quest-type", index), ct).ConfigureAwait(false);
                // The pick is applied in the window's next update, then the list rebuilds: wait for the count to move.
                var total = E2eUiChecks.PageTotal((await PagesAsync(window, "npcs", c => E2eUiChecks.PageTotal(c.Selected) != all).ConfigureAwait(false))?.Selected);
                if (E2eUiChecks.FilterProblem(total, E2eListSeed.CharactersOfType(type), all) is { } problem)
                    problems.Add($"filter '{label}': {problem}");
            }
            await _ui.StepAsync(window, E2eSweepSteps.PickStep("quest-type", 0), ct).ConfigureAwait(false);
            var reset = E2eUiChecks.PageTotal((await PagesAsync(window, "npcs", c => E2eUiChecks.PageTotal(c.Selected) == all).ConfigureAwait(false))?.Selected);
            if (reset != all) problems.Add($"filter back to '{pick.Options[0]}' counts {reset?.ToString(CultureInfo.InvariantCulture) ?? "?"} instead of {all?.ToString(CultureInfo.InvariantCulture) ?? "?"}");
        }
        finally
        {
            await _ui.CloseAsync(window, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Runs <paramref name="body"/> under the frame watchdog (telemetry op <paramref name="op"/>); a freeze is a problem.</summary>
    private async Task<string> MeasuredAsync(E2eContext ctx, string op, Func<Task> body, List<string> problems, string? what = null)
    {
        if (_frames == null)
        {
            await body().ConfigureAwait(false);
            return "no frame monitor";
        }
        var measured = await _frames.MeasureAsync(op, body).ConfigureAwait(false);
        ctx.State.Telemetry.Ops.RemoveAll(o => o.Op == measured.Op);
        ctx.State.Telemetry.Ops.Add(measured);
        ctx.Save();
        if (measured.Frames.MaxMs > ctx.State.Telemetry.FreezeLimitMs)
            problems.Add($"{(what == null ? "" : what + " ")}froze the game ({measured.Frames.MaxMs:0} ms frame > {ctx.State.Telemetry.FreezeLimitMs:0} ms)");
        return measured.Frames.ToString();
    }
}
