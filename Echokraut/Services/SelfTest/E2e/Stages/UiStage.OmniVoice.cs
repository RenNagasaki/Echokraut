using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Echokraut.Localization;
using Echokraut.Windows.Native;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;

namespace Echokraut.Services.SelfTest.E2e.Stages;

/// <summary>
/// Parts <c>omnivoice-steps</c> and <c>omnivoice-old-installer</c> (release test plan R2b): the OmniVoice diffusion
/// steps option in the Backend tab and the first-time wizard as the user sees it (scrolled to the end, also in French
/// and Japanese), and mixed state 2: an installer older than the one that passes the steps keeps the engine running
/// and only shows the mismatch text. Only for EchokrauTTS local with engine omnivoice.
/// </summary>
public sealed partial class UiStage
{
    public const string OmniVoiceStepsMark = "ui-omnivoice-steps";
    public const string OmniVoiceRemoteInstallerMark = "ui-omnivoice-remote-installer";
    /// <summary>The installer before <see cref="OmniVoiceStepsText.MinInstallerVersion"/>: steps not passed.</summary>
    public const string OldInstallerVersion = "ELI-1.3.3.0";
    public const string OmniVoiceEngine = "omnivoice";

    private static readonly ClientLanguage[] OverrideLanguages = [ClientLanguage.French, ClientLanguage.Japanese];

    private bool OmniVoiceLocal(out string? skip)
    {
        skip = _config.BackendSelection != TTSBackends.EchokrauTTS ? "backend is not EchokrauTTS"
            : _config.EchokrauTts.InstanceType != AlltalkInstanceType.Local ? "EchokrauTTS is not in Local mode"
            : !_config.EchokrauTts.LocalInstall ? "no local EchokrauTTS install"
            : _config.EchokrauTts.TtsBackendArg != OmniVoiceEngine ? $"active engine is {_config.EchokrauTts.TtsBackendArg}, not {OmniVoiceEngine}"
            : null;
        return skip == null;
    }

    /// <summary>True once the engine runs and its /health named the steps it uses (bounded by the status wait).</summary>
    private async Task<bool> WaitForActiveStepsAsync(CancellationToken ct)
    {
        var until = DateTime.UtcNow + _statusWait;
        while (!(_engine.InstanceRunning && _engine.ActiveOmniVoiceSteps != null))
        {
            if (DateTime.UtcNow >= until) return false;
            await Task.Delay(_poll, ct).ConfigureAwait(false);
        }
        return true;
    }

    /// <summary>
    /// Runs <paramref name="round"/> in the client language, then in French and Japanese through <see cref="Loc.Override"/>
    /// (never the client), every window closed before and after so it is rebuilt in that language. Returns the round names.
    /// </summary>
    private async Task<List<string>> InEachLanguageAsync(Func<string, CancellationToken, Task> round, CancellationToken ct)
    {
        var client = _language();
        var names = new List<string>();
        foreach (var lang in new ClientLanguage?[] { null }.Concat(OverrideLanguages.Where(l => l != client).Select(l => (ClientLanguage?)l)))
        {
            ct.ThrowIfCancellationRequested();
            await CloseAllAsync(ct).ConfigureAwait(false);
            var name = lang?.ToString() ?? $"{client} (client)";
            using (lang is { } l ? ForeignLanguage(l) : null)
            {
                await round(name, ct).ConfigureAwait(false);
                await CloseAllAsync(ct).ConfigureAwait(false);
            }
            names.Add(name);
        }
        return names;
    }

    // ── omnivoice-steps ─────────────────────────────────────────────────────

    private async Task<SelfTestResult> OmniVoiceStepsAsync(E2eContext ctx, CancellationToken ct)
    {
        if (!OmniVoiceLocal(out var skip)) return SelfTestResult.Skip(skip + ".");
        var running = await WaitForActiveStepsAsync(ct).ConfigureAwait(false);
        var problems = new List<string>();
        var rounds = await InEachLanguageAsync(async (name, c) =>
            problems.AddRange((await StepsRoundAsync(c).ConfigureAwait(false)).Select(p => $"{name}: {p}")), ct).ConfigureAwait(false);
        await CloseAllAsync(ct).ConfigureAwait(false);
        var status = running ? $"status '{ExpectedStatus()}'" : "engine not running with known steps, status line hidden";
        return problems.Count == 0
            ? SelfTestResult.Pass($"Backend tab + wizard in {string.Join(", ", rounds)}: caption, selected option and {status} shown in full, " +
                                  $"nothing below cut off, dropdown lists {EchokrauTtsData.OmniVoiceStepOptions.Length} options, engine list starts with OmniVoice.")
            : SelfTestResult.Fail(string.Join("; ", problems) + ".");
    }

    private async Task<List<string>> StepsRoundAsync(CancellationToken ct)
    {
        var problems = new List<string>();
        var read = await _backendTab.ReadOmniVoiceStepsAsync(ct).ConfigureAwait(false);
        if (read.AtEnd != null) Seen(read.AtEnd);
        if (read.Error != null) problems.Add("Backend tab: " + read.Error);
        else
        {
            if (StepsGroupProblem(read.AtEnd!) is { } group) problems.Add("Backend tab: " + group);
            if (StepsDropdownProblem(read.AtEnd!, read.Open!) is { } dropdown) problems.Add("Backend tab steps dropdown: " + dropdown);
        }
        var engines = await _backendTab.ReadEngineDropdownAsync(ct).ConfigureAwait(false);
        if (engines.Error != null) problems.Add("Backend tab engine dropdown: " + engines.Error);
        else if (EngineDropdownJudgement(engines).Problem is { } rendered) problems.Add("Backend tab engine dropdown: " + rendered);
        if (FirstEngineProblem(listUnavailable: true) is { } first) problems.Add("Backend tab engine list: " + first);
        problems.AddRange((await WizardStepsAsync(ct).ConfigureAwait(false)).Select(p => "wizard: " + p));
        return problems;
    }

    /// <summary>
    /// Wizard step 1 with EchokrauTTS + Local (never installing): scrolled to the end, the option group, the steps dropdown
    /// and the engine dropdown (only the engines the release contains). Engine and mode are put back in every case.
    /// </summary>
    private async Task<List<string>> WizardStepsAsync(CancellationToken ct)
    {
        var problems = new List<string>();
        var mode = _config.EchokrauTts.InstanceType;
        var engine = _config.BackendSelection;
        try
        {
            if (await _ui.OpenAsync(OwnedWindowIds.FirstTime, ct).ConfigureAwait(false) is { } openError) return [openError];
            await _onFramework(() =>
            {
                _wizard.ChooseEngine(TTSBackends.EchokrauTTS);
                _wizard.ChooseMode(AlltalkInstanceType.Local);
            }).ConfigureAwait(false);
            await _ui.SettleAsync(ct).ConfigureAwait(false);
            if (await _ui.StepAsync(OwnedWindowIds.FirstTime, NativeFirstTimeWindow.ScrollEndStep, ct).ConfigureAwait(false) is { } scrollError)
                return [scrollError];
            var atEnd = await _ui.StateAsync(OwnedWindowIds.FirstTime).ConfigureAwait(false);
            if (atEnd is not { IsOpen: true }) return ["wizard closed after scrolling"];
            Seen(atEnd);
            if (StepsGroupProblem(atEnd) is { } group) problems.Add(group);
            var steps = await OpenedAsync(OwnedWindowIds.FirstTime, NativeConfigWindow.OmniVoiceStepsDropDown, ct).ConfigureAwait(false);
            if (steps.Error != null) problems.Add("steps dropdown: " + steps.Error);
            else if (StepsDropdownProblem(atEnd, steps.Open!) is { } dropdown) problems.Add("steps dropdown: " + dropdown);

            var engines = await OpenedAsync(OwnedWindowIds.FirstTime, "engine", ct).ConfigureAwait(false);
            if (engines.Error != null) problems.Add("engine dropdown: " + engines.Error);
            else
            {
                var options = EngineOptions(listUnavailable: false);
                var selected = TtsEngineAvailability.LabelFor(options, _config.EchokrauTts.TtsBackendArg);
                if (E2eUiChecks.DropdownProblem(atEnd.Texts, engines.Open!.Texts, options.Select(o => o.Label).ToList(), selected) is { } p)
                    problems.Add("engine dropdown: " + p);
            }
            if (FirstEngineProblem(listUnavailable: false) is { } first) problems.Add("engine list: " + first);
            await _ui.StepAsync(OwnedWindowIds.FirstTime, NativeFirstTimeWindow.ScrollStartStep, ct).ConfigureAwait(false);
        }
        finally
        {
            await _onFramework(() =>
            {
                _wizard.ChooseEngine(engine);
                _wizard.ChooseMode(mode);
            }).ConfigureAwait(false);
            await _ui.CloseAsync(OwnedWindowIds.FirstTime, ct).ConfigureAwait(false);
        }
        if (_config.EchokrauTts.InstanceType != mode || _config.BackendSelection != engine)
            problems.Add($"engine/mode not put back ({_config.BackendSelection}/{_config.EchokrauTts.InstanceType})");
        return problems;
    }

    /// <summary>A window's dropdown opened (state read) and closed again.</summary>
    private async Task<(OwnedWindowState? Open, string? Error)> OpenedAsync(string window, string dropdown, CancellationToken ct)
    {
        if (await _ui.StepAsync(window, $"dropdown:{dropdown}:open", ct).ConfigureAwait(false) is { } error) return (null, error);
        var open = await _ui.StateAsync(window).ConfigureAwait(false);
        await _ui.StepAsync(window, $"dropdown:{dropdown}:close", ct).ConfigureAwait(false);
        return open is { IsOpen: true } ? (open, null) : (null, "window closed while the dropdown was open");
    }

    private IReadOnlyList<TtsEngineOption> EngineOptions(bool listUnavailable) =>
        TtsEngineAvailability.ForConfig(_engine.AvailableEngines, _config.EchokrauTts, _engine.LatestWrapperVersion,
            _engine.ClientLanguageCode, listUnavailable, Loc.S);

    private string? FirstEngineProblem(bool listUnavailable)
    {
        var first = EngineOptions(listUnavailable).FirstOrDefault();
        return first?.Id == OmniVoiceEngine ? null : $"first entry is '{first?.Id ?? "(none)"}', not {OmniVoiceEngine}";
    }

    private IReadOnlyList<PocketOption> StepOptions() => OmniVoiceStepsText.Options(Loc.S);

    private string ExpectedStatus() => OmniVoiceStepsText.Status(_config.EchokrauTts.OmniVoiceStepsEffective,
        _engine.ActiveOmniVoiceSteps, _engine.InstanceRunning, _config.InstalledInstallerVersion, Loc.S);

    /// <summary>Every status text the line could show; all but the expected one must be absent.</summary>
    private IEnumerable<string> OtherStatuses(string expected)
    {
        var values = EchokrauTtsData.OmniVoiceStepOptions;
        return values.SelectMany(selected => values.Select(active =>
                OmniVoiceStepsText.Status(selected, active, true, _config.InstalledInstallerVersion, Loc.S)))
            .Where(s => !string.Equals(s, expected, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal);
    }

    /// <summary>Caption, selected option and the status line (or none) as <see cref="E2eUiChecks.OptionGroupProblem"/> judges them.</summary>
    private string? StepsGroupProblem(OwnedWindowState state)
    {
        var status = ExpectedStatus();
        var selected = PocketOptionLabels.LabelOf(StepOptions(), _config.EchokrauTts.OmniVoiceStepsEffective);
        List<string> required = [Loc.S(OmniVoiceStepsText.Caption), selected];
        if (status.Length > 0) required.Add(status);
        return E2eUiChecks.OptionGroupProblem(state.Texts, required, OtherStatuses(status), IsSectionHeader);
    }

    private static bool IsSectionHeader(string text) =>
        text.StartsWith(CollapsedMark + " ", StringComparison.Ordinal) || text.StartsWith(ExpandedMark + " ", StringComparison.Ordinal);

    private string? StepsDropdownProblem(OwnedWindowState closed, OwnedWindowState open)
    {
        var options = StepOptions();
        var selected = PocketOptionLabels.LabelOf(options, _config.EchokrauTts.OmniVoiceStepsEffective);
        return E2eUiChecks.FullDropdownProblem(closed.Texts, open.Texts, options.Select(o => o.Label).ToList(), selected);
    }

    // ── omnivoice-old-installer (mixed state 2) ─────────────────────────────

    /// <summary>
    /// Installed and remote installer set to <see cref="OldInstallerVersion"/>, then the steps changed as the dropdown does:
    /// the value is saved, the engine is not restarted (Info log "not restarting", never starting, running throughout, no new
    /// installer Mode line) and the Backend tab shows the new option with the mismatch text, also in French and Japanese.
    /// Raw steps, installed and remote installer version are put back on every path (a restarted stage first).
    /// </summary>
    private async Task<SelfTestResult> OmniVoiceOldInstallerAsync(E2eContext ctx, CancellationToken ct)
    {
        await RestoreOldInstallerAsync(ctx).ConfigureAwait(false);
        if (!OmniVoiceLocal(out var skip)) return SelfTestResult.Skip(skip + ".");
        if (_remoteUrls == null) return SelfTestResult.Skip("No remote URL service wired.");
        if (!await WaitForActiveStepsAsync(ct).ConfigureAwait(false))
            return SelfTestResult.Fail($"engine not running with known steps within {_statusWait.TotalSeconds:0} s (InstanceRunning {_engine.InstanceRunning}, /health steps {_engine.ActiveOmniVoiceSteps?.ToString() ?? "none"}).");

        var active = _engine.ActiveOmniVoiceSteps!.Value;
        var target = EchokrauTtsData.OmniVoiceStepOptions.First(o => o != _config.EchokrauTts.OmniVoiceStepsEffective);
        ctx.State.Marks[OmniVoiceStepsMark] = _config.EchokrauTts.OmniVoiceSteps.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ctx.State.Marks[OmniVoiceRemoteInstallerMark] = _remoteUrls.Urls.InstallerVersion;
        ctx.Save();
        var problems = new List<string>();
        try
        {
            await _onFramework(() =>
            {
                E2eOptions.Set(ctx.State, _config, nameof(Configuration.InstalledInstallerVersion), OldInstallerVersion);
                _remoteUrls.Urls.InstallerVersion = OldInstallerVersion;
            }).ConfigureAwait(false);
            // The touched option is on record before the old version reaches the saved config.
            ctx.Save();
            await _onFramework(_config.Save).ConfigureAwait(false);

            var before = new HashSet<LogMessage>(await _backendLog().ConfigureAwait(false), ReferenceEqualityComparer.Instance);
            var wrapperLog = _wrapperLog(ctx.Request.InstallRoot);
            var logMark = wrapperLog.Mark();
            await _onFramework(() => _engine.SetOmniVoiceSteps(target)).ConfigureAwait(false);

            var (starting, stopped) = (false, false);
            var until = DateTime.UtcNow + _noRestartWindow;
            do
            {
                starting |= _engine.InstanceStarting;
                stopped |= !_engine.InstanceRunning;
                if (DateTime.UtcNow >= until) break;
                await Task.Delay(_poll, ct).ConfigureAwait(false);
            } while (true);

            var added = (await _backendLog().ConfigureAwait(false)).Where(m => !before.Contains(m)).ToList();
            var modeLines = E2eInstallerLog.WrapperModeLines(wrapperLog.Since(logMark));
            problems.AddRange(E2eUiChecks.NoRestartProblems(added, target, starting, stopped, modeLines.Count));
            if (_config.EchokrauTts.OmniVoiceSteps != target) problems.Add($"steps not saved ({_config.EchokrauTts.OmniVoiceSteps} instead of {target})");
            if (_engine.ActiveOmniVoiceSteps is { } now && now != active) problems.Add($"engine now runs {now} steps instead of {active}");

            await InEachLanguageAsync(async (name, c) =>
            {
                var expected = ExpectedStatus();
                var running = OmniVoiceStepsText.Status(active, active, true, _config.InstalledInstallerVersion, Loc.S);
                if (expected.Length == 0 || expected == running) problems.Add($"{name}: no mismatch text expected ('{expected}')");
                var read = await _backendTab.ReadOmniVoiceStepsAsync(c).ConfigureAwait(false);
                if (read.AtEnd != null) Seen(read.AtEnd);
                if (read.Error != null) problems.Add($"{name}: Backend tab: {read.Error}");
                else if (StepsGroupProblem(read.AtEnd!) is { } group) problems.Add($"{name}: {group}");
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            await RestoreOldInstallerAsync(ctx).ConfigureAwait(false);
            await CloseAllAsync(CancellationToken.None).ConfigureAwait(false);
        }
        if (_engine.InstanceStarting || !_engine.InstanceRunning) problems.Add("engine not running after the put-back");
        return problems.Count == 0
            ? SelfTestResult.Pass($"Installer {OldInstallerVersion} (installed + remote): steps {target} saved, no restart within " +
                                  $"{_noRestartWindow.TotalSeconds:0} s (Info 'not restarting', no Mode line), engine kept {active} steps, " +
                                  "mismatch text shown in full in client language, French and Japanese; all put back.")
            : SelfTestResult.Fail(string.Join("; ", problems) + ".");
    }

    /// <summary>Puts raw steps, remote and installed installer version back from the marks (no setter, no restart).</summary>
    private async Task RestoreOldInstallerAsync(E2eContext ctx)
    {
        var marks = ctx.State.Marks;
        if (!marks.ContainsKey(OmniVoiceStepsMark) && !marks.ContainsKey(OmniVoiceRemoteInstallerMark)
            && !ctx.State.TouchedOptions.ContainsKey(nameof(Configuration.InstalledInstallerVersion))) return;
        await _onFramework(() =>
        {
            if (marks.TryGetValue(OmniVoiceStepsMark, out var raw) && int.TryParse(raw, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var steps))
                _config.EchokrauTts.OmniVoiceSteps = steps;
            if (marks.TryGetValue(OmniVoiceRemoteInstallerMark, out var remote) && _remoteUrls != null)
                _remoteUrls.Urls.InstallerVersion = remote;
            E2eOptions.Restore(ctx.State, _config, [nameof(Configuration.InstalledInstallerVersion)]);
            _config.Save();
        }).ConfigureAwait(false);
        marks.Remove(OmniVoiceStepsMark);
        marks.Remove(OmniVoiceRemoteInstallerMark);
        ctx.Save();
    }
}
