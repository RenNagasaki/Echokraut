using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Windows.E2eUi;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;

namespace Echokraut.Services.SelfTest.E2e.Stages;

/// <summary>
/// Parts <c>controls</c> and <c>lists</c> (plan docs/plans/ingame-e2e.md › C1). <c>controls</c>: every dropdown whose
/// pick has no lasting effect picked entry by entry and put back, every config slider moved to min, max and the
/// middle and put back (user decision 2026-11-26: sliders may change the E2E config if the original comes back; the
/// original is in <c>touchedOptions</c> first, so <c>cleanup</c> restores it after a crash). <c>lists</c>: 100+ rows
/// seeded (<see cref="E2eListSeed"/>), every recycled list (Voices, Phonetics, VCM NPCs, the seeded NPC's clips, the
/// General log) scrolled to its end and back, the clip and log full texts opened, the VCM quest-type filter judged on
/// the seeded split. The seed stays for <c>search</c>, which removes it.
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

    internal const string PhoneticsTab = "tab:phonetics";
    internal const string PhoneticsList = "phonetics";
    internal const string NpcsTab = "tab:npcs";
    internal const string NpcsList = "npcs";
    internal const string ClipsList = "clips";
    internal const string OpenFirstRowStep = "tree:open-first-row";
    internal const string GeneralLogsTab = "tab:logs/None";
    internal const string GeneralLogsList = "logs/None";
    internal const string LogsTextList = "logs";
    internal const string SearchInput = "search";

    /// <summary>The General log source's "always jump to bottom", off for the walk (a new line would pull the list down).</summary>
    internal static readonly string GeneralJumpToBottom = E2eOptions.LogSourceOption(TextSource.None, nameof(LogSourceConfig.JumpToBottom));

    /// <summary>End steps a walk over a list that grows while it is walked may take (new lines move its end).</summary>
    internal const int LiveEndAttempts = 3;

    /// <summary>Text of the seeded clip <paramref name="clip"/> (1-based) of <c>Echokraut Selftest 001</c>.</summary>
    internal static string SeededClipText(int clip) => E2eListSeed.ClipText(E2eListSeed.CharacterName(1), clip);

    /// <summary>
    /// First and last row of the seeded NPC's clips in the detail window: it sorts by text source, timestamp, text; the
    /// seed writes one source in clip order, so clip 1 is first and the last clip last (pinned in E2eListSeedTests).
    /// </summary>
    internal static (string First, string Last) SeededClipRange => (SeededClipText(1), SeededClipText(E2eListSeed.DetailClips));

    /// <summary>A clip row shows its text cut to one line (<c>OneLineText</c>), so a row counts when it starts with the text.</summary>
    private static bool ShowsClip(IEnumerable<OwnedWindowText> texts, string text) =>
        texts.Any(t => t.Text.StartsWith(text, StringComparison.Ordinal));

    private async Task<SelfTestResult> ListsAsync(E2eContext ctx, CancellationToken ct)
    {
        if (_seed == null) return SelfTestResult.Skip("No list seed wired.");
        if (_voiceKey() is not { Length: > 0 } voice) return SelfTestResult.Fail("no enabled voice for the seeded characters.");
        var problems = new List<string>();
        var walked = new List<string>();
        async Task Walk(string name, Func<Task<string?>> walk)
        {
            // One frame window per list, so a freeze names the list that caused it.
            string? summary = null;
            var frames = await MeasuredAsync(ctx, $"ui-lists:{name}", async () => summary = await walk().ConfigureAwait(false),
                problems, name).ConfigureAwait(false);
            if (summary != null) walked.Add($"{summary}, frames {frames}");
        }
        try
        {
            await EnsureSeededAsync(ctx, voice).ConfigureAwait(false);
            await Walk(VoicesList, () => VoiceListWalkAsync(OwnedWindowIds.Config, VoicesTab, VoicesAtLeast, problems, ct)).ConfigureAwait(false);
            var phonetics = await OnFrameworkAsync(_phoneticOriginals).ConfigureAwait(false);
            await Walk(PhoneticsList, () => ListWalkAsync(OwnedWindowIds.Config, PhoneticsTab, PhoneticsList, E2eListSeed.Phonetics,
                Ends(phonetics), problems, ct)).ConfigureAwait(false);
            var headers = await OnFrameworkAsync(_npcHeaders).ConfigureAwait(false);
            await Walk(NpcsList, () => ListWalkAsync(OwnedWindowIds.VoiceClipManager, NpcsTab, NpcsList, E2eListSeed.Characters,
                Ends(headers), problems, ct)).ConfigureAwait(false);
            await Walk(ClipsList, () => ClipsWalkAsync(problems, ct)).ConfigureAwait(false);
            await Walk(GeneralLogsList, () => LogsWalkAsync(ctx, problems, ct)).ConfigureAwait(false);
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
    /// First and last of <paramref name="names"/> as the Phonetics list and the VCM tree sort them (ordinal, any case); null
    /// when there is none. Sorted here, never through the windows' helpers, so the expectation stays independent.
    /// </summary>
    internal static (string First, string Last)? Ends(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return null;
        var sorted = names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        return (sorted[0], sorted[^1]);
    }

    private async Task<T> OnFrameworkAsync<T>(Func<T> read)
    {
        T value = default!;
        await _onFramework(() => value = read()).ConfigureAwait(false);
        return value;
    }

    /// <summary>
    /// A search and a quest-type pick left behind at close: the reopened VCM builds new, empty controls, so it must not
    /// keep filtering by them (it did until 2026-12-06: 1 of 120 NPCs after the clips walk's search).
    /// </summary>
    private async Task<string?> NarrowVcmAsync(CancellationToken ct)
    {
        const string window = OwnedWindowIds.VoiceClipManager;
        if (await _ui.OpenAsync(window, ct).ConfigureAwait(false) is { } openError) return openError;
        try
        {
            if (await _ui.StepAsync(window, E2eSweepSteps.TypeStep(SearchInput, VcmTerm), ct).ConfigureAwait(false) is { } typeError)
                return $"{window} type '{VcmTerm}': {typeError}";
            if (await _ui.StepAsync(window, E2eSweepSteps.PickStep("quest-type", 1), ct).ConfigureAwait(false) is { } pickError)
                return $"{window} quest-type pick: {pickError}";
            return null;
        }
        finally
        {
            await _ui.CloseAsync(window, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Part <c>reopen-lists</c>: every seeded list closed and opened again, then only the tab a user clicks to see it (none
    /// for the VCM, which opens on its list) — the list must show its rows without a search or scroll.
    /// </summary>
    private async Task<SelfTestResult> ReopenListsAsync(E2eContext ctx, CancellationToken ct)
    {
        if (_seed == null) return SelfTestResult.Skip("No list seed wired.");
        if (_voiceKey() is not { Length: > 0 } voice) return SelfTestResult.Fail("no enabled voice for the seeded characters.");
        await EnsureSeededAsync(ctx, voice).ConfigureAwait(false);
        (string Window, string? Tab, string List, int AtLeast, bool GameVoiceAbove)[] lists =
        [
            (OwnedWindowIds.Config, VoicesTab, VoicesList, VoicesAtLeast, true),
            (OwnedWindowIds.Config, PhoneticsTab, PhoneticsList, E2eListSeed.Phonetics, false),
            (OwnedWindowIds.VoiceClipManager, null, NpcsList, E2eListSeed.Characters, false),
        ];
        var problems = new List<string>();
        var seen = new List<string>();
        foreach (var (window, tab, list, atLeast, gameVoiceAbove) in lists)
        {
            await CloseAllAsync(ct).ConfigureAwait(false);
            if (window == OwnedWindowIds.VoiceClipManager && await NarrowVcmAsync(ct).ConfigureAwait(false) is { } narrowError)
            {
                problems.Add(narrowError);
                continue;
            }
            // Opened and closed once before, so this open is a reopen of the same window object.
            if (await _ui.OpenAsync(window, ct).ConfigureAwait(false) is { } openError) { problems.Add(openError); continue; }
            if (tab != null && await _ui.StepAsync(window, tab, ct).ConfigureAwait(false) is { } tabError) { problems.Add($"{tab}: {tabError}"); continue; }
            async Task<int?> Rows() => (await ListAsync(window, list, c => c.Max >= atLeast).ConfigureAwait(false))?.Max;
            var rows = gameVoiceAbove
                ? await WithGameVoiceCollapsedAsync(window, Rows, ct).ConfigureAwait(false)
                : await Rows().ConfigureAwait(false);
            if (rows == null || rows < atLeast)
                problems.Add($"{list} after reopening the window shows {(rows is > 0 ? $"{rows} rows" : "no rows")}, it has at least {atLeast}");
            seen.Add($"{list} {rows?.ToString(CultureInfo.InvariantCulture) ?? "?"} rows");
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
            var names = _voices().Select(v => v.VoiceName).OrderBy(n => n).ToList();
            if (names.Count == 0) { problems.Add("no voice to expect in the list"); return null; }
            return await WithGameVoiceCollapsedAsync(window,
                () => WalkListAsync(window, VoicesList, atLeast, (names[0], names[^1]), E2eUiChecks.ShowsName, 1, problems, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            await _ui.CloseAsync(window, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Opens <paramref name="window"/>, shows <paramref name="tab"/> and walks <paramref name="list"/> to its end and back
    /// (<see cref="WalkListAsync"/>); <paramref name="whileOpen"/> runs after the walk, before the window closes.
    /// </summary>
    internal async Task<string?> ListWalkAsync(string window, string? tab, string list, int atLeast, (string First, string Last)? expected,
        List<string> problems, CancellationToken ct, int endAttempts = 1, Func<Task>? whileOpen = null)
    {
        if (await _ui.OpenAsync(window, ct).ConfigureAwait(false) is { } openError) { problems.Add(openError); return null; }
        try
        {
            if (tab != null && await _ui.StepAsync(window, tab, ct).ConfigureAwait(false) is { } tabError) { problems.Add($"{window} {tab}: {tabError}"); return null; }
            var summary = await WalkListAsync(window, list, atLeast, expected, E2eUiChecks.ShowsName, endAttempts, problems, ct).ConfigureAwait(false);
            if (summary != null && whileOpen != null) await whileOpen().ConfigureAwait(false);
            return summary;
        }
        finally
        {
            await _ui.CloseAsync(window, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The list's end step, then its start step, judged with <see cref="E2eUiChecks.ListScrollProblem(int,int,int,int,int,bool,bool)"/>:
    /// at the end the first visible row is <c>total - visible</c>, the last expected name shown and the first one gone; back
    /// at row 0. A VCM tree counts headers: its visible headers are always a run, so at the end the last header is shown and
    /// the same condition holds, also when the last header's rows fill the view (then it is the only visible header). With
    /// no <paramref name="expected"/> names only the rows are judged. A list that grows while walked gets up to
    /// <paramref name="endAttempts"/> end steps: new lines between the step and the read move its end.
    /// </summary>
    private async Task<string?> WalkListAsync(string window, string list, int atLeast, (string First, string Last)? expected,
        Func<IEnumerable<OwnedWindowText>, string, bool> shows, int endAttempts, List<string> problems, CancellationToken ct)
    {
        if (await ListAsync(window, list).ConfigureAwait(false) == null) { problems.Add($"{window} has no list {list}"); return null; }

        static bool AtEnd(OwnedWindowControl c) => c.Max > 0 && c.Min == Math.Max(0, c.Max - c.Value);
        OwnedWindowControl? end = null;
        OwnedWindowState? atEnd = null;
        for (var attempt = 0; attempt < Math.Max(1, endAttempts) && (end == null || !AtEnd(end)); attempt++)
        {
            if (await _ui.StepAsync(window, E2eSweepSteps.ListEndStep(list), ct).ConfigureAwait(false) is { } endError) { problems.Add($"{list} end: {endError}"); return null; }
            end = await ListAsync(window, list, AtEnd).ConfigureAwait(false);
            atEnd = await _ui.StateAsync(window).ConfigureAwait(false);
        }
        if (end == null || atEnd == null) { problems.Add($"{list} lost after scrolling to the end"); return null; }
        Seen(atEnd);

        if (await _ui.StepAsync(window, E2eSweepSteps.ListStartStep(list), ct).ConfigureAwait(false) is { } startError) { problems.Add($"{list} start: {startError}"); return null; }
        var back = await ListAsync(window, list, c => c.Min == 0).ConfigureAwait(false);
        if (back == null) { problems.Add($"{list} lost after scrolling back"); return null; }

        if (expected is var (first, last))
        {
            if (E2eUiChecks.ListScrollProblem(end.Max, atLeast, end.Min, end.Value, back.Min,
                    shows(atEnd.Texts, last), shows(atEnd.Texts, first)) is { } named)
                problems.Add($"{list} (first '{first}', last '{last}'): {named}");
        }
        else if (E2eUiChecks.ListScrollProblem(end.Max, atLeast, end.Min, end.Value, back.Min) is { } rows)
            problems.Add($"{list}: {rows}");
        return $"{list} {end.Max.ToString(CultureInfo.InvariantCulture)} rows, end at row {end.Min.ToString(CultureInfo.InvariantCulture)} ({end.Value.ToString(CultureInfo.InvariantCulture)} visible)";
    }

    /// <summary>
    /// The seeded NPC's clips: VCM search for its exact name, its first row opens the detail window, the clip list walked
    /// (a row shows its text cut to one line, so rows match the seed's texts by start), then the first clip's full text.
    /// </summary>
    internal async Task<string?> ClipsWalkAsync(List<string> problems, CancellationToken ct)
    {
        const string vcm = OwnedWindowIds.VoiceClipManager;
        const string detail = OwnedWindowIds.VoiceClipDetail;
        var name = E2eListSeed.CharacterName(1);
        if (await _ui.OpenAsync(vcm, ct).ConfigureAwait(false) is { } openError) { problems.Add(openError); return null; }
        try
        {
            var found = await TypeAndCountAsync(vcm, SearchInput, NpcsList, name, 1, ct).ConfigureAwait(false);
            if (found.Error != null || found.Total != 1)
            {
                problems.Add(found.Error ?? $"VCM search '{name}' counts {found.Total?.ToString(CultureInfo.InvariantCulture) ?? "?"} NPCs instead of 1");
                return null;
            }
            if (await _ui.StepAsync(vcm, OpenFirstRowStep, ct).ConfigureAwait(false) is { } rowError) { problems.Add($"{OpenFirstRowStep}: {rowError}"); return null; }
            if (await SettledStateAsync(detail, s => s.IsOpen).ConfigureAwait(false) is not { IsOpen: true })
            {
                problems.Add($"{OpenFirstRowStep} did not open {detail}");
                return null;
            }
            var summary = await WalkListAsync(detail, ClipsList, E2eListSeed.DetailClips, SeededClipRange, ShowsClip, 1, problems, ct).ConfigureAwait(false);
            if (summary != null
                && await FullTextAsync(detail, ClipsList, s => E2eUiChecks.FullTextProblem(s, SeededClipRange.First), ct).ConfigureAwait(false) is { } textProblem)
                problems.Add($"{ClipsList} full text: {textProblem}");
            return summary;
        }
        finally
        {
            await _ui.CloseAsync(detail, ct).ConfigureAwait(false);
            await _ui.CloseAsync(vcm, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The General log list (rows only: the run keeps logging) with "always jump to bottom" off for the walk (recorded in
    /// <c>touchedOptions</c> first, put back in any case), then the first visible entry's full text.
    /// </summary>
    internal async Task<string?> LogsWalkAsync(E2eContext ctx, List<string> problems, CancellationToken ct)
    {
        await _onFramework(() => E2eOptions.Set(ctx.State, _config, GeneralJumpToBottom, false)).ConfigureAwait(false);
        ctx.Save();
        try
        {
            return await ListWalkAsync(OwnedWindowIds.Config, GeneralLogsTab, GeneralLogsList, 1, null, problems, ct, LiveEndAttempts,
                async () =>
                {
                    if (await FullTextAsync(OwnedWindowIds.Config, LogsTextList, E2eUiChecks.LogEntryTextProblem, ct).ConfigureAwait(false) is { } problem)
                        problems.Add($"{GeneralLogsList} full text: {problem}");
                }).ConfigureAwait(false);
        }
        finally
        {
            await _onFramework(() =>
            {
                E2eOptions.Restore(ctx.State, _config, [GeneralJumpToBottom]);
                _config.Save();
            }).ConfigureAwait(false);
            ctx.Save();
        }
    }

    /// <summary>
    /// Runs <c>text:&lt;list&gt;:open-first</c> in <paramref name="window"/>, waits until the popup passes
    /// <paramref name="judge"/> (it fills in its next frames) and closes it again; the judgement of the last read.
    /// </summary>
    private async Task<string?> FullTextAsync(string window, string list, Func<OwnedWindowState?, string?> judge, CancellationToken ct)
    {
        if (await _ui.StepAsync(window, E2eSweepSteps.TextOpenFirstStep(list), ct).ConfigureAwait(false) is { } error) return error;
        try
        {
            var popup = await SettledStateAsync(OwnedWindowIds.TextView, s => judge(s) == null).ConfigureAwait(false);
            if (popup is { IsOpen: true }) Seen(popup);
            return judge(popup);
        }
        finally
        {
            await _ui.CloseAsync(OwnedWindowIds.TextView, ct).ConfigureAwait(false);
        }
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
    /// The list control once <paramref name="until"/> holds (default: it has rows; a list builds on its first view, the
    /// VCM tree off the frame thread). The last read after <see cref="ListWait"/> otherwise; null when the list does not exist.
    /// </summary>
    private Task<OwnedWindowControl?> ListAsync(string window, string list, Func<OwnedWindowControl, bool>? until = null) =>
        SettledAsync(async () => (await _ui.ControlsAsync(window).ConfigureAwait(false))
            .FirstOrDefault(c => c.Kind == OwnedWindowControlKind.List && c.Name == list), until ?? (c => c.Max > 0));

    /// <summary>The window's state once <paramref name="done"/> holds; the last read after <see cref="ListWait"/> otherwise.</summary>
    private Task<OwnedWindowState?> SettledStateAsync(string window, Func<OwnedWindowState, bool> done) =>
        SettledAsync(() => _ui.StateAsync(window), done);

    private async Task<T?> SettledAsync<T>(Func<Task<T?>> read, Func<T, bool> done) where T : class
    {
        T? last;
        var deadline = _time.GetUtcNow() + ListWait;
        var attempts = 0;
        do
        {
            await _ui.SettleAsync(CancellationToken.None).ConfigureAwait(false);
            last = await read().ConfigureAwait(false);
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
            var all = (await ListAsync(window, NpcsList).ConfigureAwait(false))?.Max;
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
                // The pick is applied in the window's next update, then the tree rebuilds off the frame thread: wait for the count to move.
                var total = (await ListAsync(window, NpcsList, c => c.Max != all).ConfigureAwait(false))?.Max;
                if (E2eUiChecks.FilterProblem(total, E2eListSeed.CharactersOfType(type), all) is { } problem)
                    problems.Add($"filter '{label}': {problem}");
            }
            await _ui.StepAsync(window, E2eSweepSteps.PickStep("quest-type", 0), ct).ConfigureAwait(false);
            var reset = (await ListAsync(window, NpcsList, c => c.Max == all).ConfigureAwait(false))?.Max;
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
