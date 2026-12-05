using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Echokraut.Windows.Native;
using Echokraut.Services;
using Echokraut.Services.SelfTest;
using Echokraut.Services.SelfTest.E2e;
using Echokraut.Services.SelfTest.E2e.Stages;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Services;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

/// <summary>Stage <c>ui</c> against a simulated set of own windows (the window manager's side of the probes).</summary>
[Collection(LocOverrideCollection.Name)]
public class UiStageTests
{
    // As Plugin.PluginVersion spells it (with "v"); the changelog resources and entries name it "v0.19.3.3" too.
    private const string Version = "v0.19.3.3";

    private readonly FakeWindows _windows = new();
    private readonly Configuration _config = new()
    {
        FirstTime = false,
        BackendSelection = TTSBackends.EchokrauTTS,
        LastSeenChangelogVersion = Version,
        EchokrauTts = { InstanceType = AlltalkInstanceType.Local, LocalInstall = true, TtsEngine = "xtts", AutoStartLocalInstance = false },
    };
    private readonly Mock<IEchokrauTtsInstanceService> _ek = new();
    private readonly Mock<IAlltalkInstanceService> _at = new();
    private readonly Mock<IBackendService> _backend = new();
    private readonly Mock<IBatchModeService> _batch = new();
    private readonly List<string> _commandsRun = [];
    private readonly HashSet<string> _registered = ["/ek", "/ekconfig", "/ekfirst", "/ekdata", "/ekt"];
    private ClientLanguage _language = ClientLanguage.English;
    private bool _touched;
    private readonly FirstTimeWizardController _wizard;
    private readonly ChangelogService _changelog;

    public UiStageTests()
    {
        _wizard = new FirstTimeWizardController(_config, _at.Object, _ek.Object, _backend.Object, _batch.Object);
        var clientState = new Mock<IClientState>();
        clientState.Setup(c => c.ClientLanguage).Returns(ClientLanguage.English);
        _changelog = new ChangelogService(new Mock<ILogService>().Object, _config, clientState.Object, Version,
            ChangelogServiceTests.Asm(
                ("Echokraut.Resources.Changelogs.v0.19.3.2_EN.txt", "old"),
                ("Echokraut.Resources.Changelogs.v0.19.3.3_EN.txt", "new")));
    }

    private Task<bool> Process(string command)
    {
        _commandsRun.Add(command);
        string? window = command switch
        {
            "/ek" => OwnedWindowIds.VoiceClipManager,
            "/ekconfig" => OwnedWindowIds.Config,
            "/ekfirst" => OwnedWindowIds.FirstTime,
            "/ekdata" => OwnedWindowIds.GameDataTools,
            _ => null,
        };
        if (window != null) _windows[window].Open = !_windows[window].Open;
        switch (command)
        {
            case "/ekt": _config.Enabled = !_config.Enabled; break;
            case "/ekttalk": _config.VoiceDialogue = !_config.VoiceDialogue; break;
            case "/ektbtalk": _config.VoiceBattleDialogue = !_config.VoiceBattleDialogue; break;
            case "/ektbubble": _config.VoiceBubble = !_config.VoiceBubble; break;
            case "/ektchat": _config.VoiceChat = !_config.VoiceChat; break;
            case "/ektcutschoice": _config.VoicePlayerChoicesCutscene = !_config.VoicePlayerChoicesCutscene; break;
            case "/ektchoice": _config.VoicePlayerChoices = !_config.VoicePlayerChoices; break;
        }
        return Task.FromResult(true);
    }

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero));
    private IReadOnlyList<EchokrautVoice> _voiceList = [];

    private UiStage Stage(string dll, Func<string, Task<bool>>? process = null) => new(
        new E2eUiDriver(_windows.Service, a => { a(); return Task.CompletedTask; }, TimeSpan.Zero, TimeSpan.FromMilliseconds(1),
            TimeSpan.FromMilliseconds(200)),
        process ?? Process, () => _registered, _config, _wizard, _changelog, _ek.Object,
        new E2eSelfReload(_ek.Object, _at.Object, _config, dll, (_, _) => Task.FromResult(false),
            () => new DateTime(2026, 11, 25, 10, 0, 0, DateTimeKind.Utc), (_, _) => _touched = true,
            TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(5),
            _windows.Service, a => { a(); return Task.CompletedTask; }, TimeSpan.FromMilliseconds(50)),
        null, a => { a(); return Task.CompletedTask; }, () => _language, Version,
        poll: TimeSpan.FromMilliseconds(1), absentWait: TimeSpan.FromMilliseconds(30),
        remoteUrls: _remoteUrls.Object, wrapperLog: _ => _wrapperLog,
        backendLog: () => Task.FromResult<IReadOnlyList<LogMessage>>(_backendLog.ToList()),
        noRestartWindow: TimeSpan.FromMilliseconds(5), statusWait: TimeSpan.FromMilliseconds(5),
        voices: () => _voiceList, time: _time);

    private readonly Mock<IRemoteUrlService> _remoteUrls = new();
    private readonly FakeWrapperLog _wrapperLog = new();
    private readonly List<LogMessage> _backendLog = [];

    internal sealed class FakeWrapperLog : IE2eWrapperLog
    {
        public readonly List<string> Lines = [];
        public long Mark() => Lines.Count;
        public IReadOnlyList<string> Since(long mark) => Lines.Skip((int)mark).ToList();
    }

    private static readonly string[] AllParts =
        ["commands", "alias", "backend-reopen", "engine-dropdown", "omnivoice-steps", "omnivoice-old-installer", "wizard", "sweep", "clamp", "loc", "lang", "changelog", "controls", "lists", "reopen-lists", "search"];

    /// <summary>A state on an E2E config where every part except <paramref name="part"/> was already reported.</summary>
    private static E2eState OnlyPart(string part)
    {
        var s = E2eStateStoreTests.State();
        s.Phase = E2ePhase.Stages;
        s.ConfigIsE2e = true;
        s.StageResults.Add(new E2eStageReport(FirstTimeStage.StageId, SelfTestOutcome.Pass, "", 0));
        foreach (var p in AllParts.Where(p => p != part))
            s.StageResults.Add(new E2eStageReport(UiStage.PartId(p), SelfTestOutcome.Pass, "", 0));
        return s;
    }

    private async Task<E2eStageReport> RunPart(string part, E2eState? state = null, Func<string, Task<bool>>? process = null)
    {
        var dll = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dll");
        File.WriteAllText(dll, "");
        try
        {
            state ??= OnlyPart(part);
            await Stage(dll, process).RunAsync(new E2eContext(state, () => { }, _ => { }), CancellationToken.None);
            return state.ResultOf(UiStage.PartId(part))!;
        }
        finally
        {
            File.Delete(dll);
        }
    }

    [Fact]
    public async Task RealConfig_IsSkipped_NothingRuns()
    {
        var state = OnlyPart("commands");
        state.ConfigIsE2e = false;

        var r = await Stage("x.dll").RunAsync(new E2eContext(state, () => { }, _ => { }), CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Empty(_commandsRun);
    }

    // ── commands + alias ───────────────────────────────────────────────────

    [Fact]
    public async Task Commands_OpenCloseAndFlipBack_Pass()
    {
        var before = (_config.Enabled, _config.VoiceChat);

        var r = await RunPart("commands");

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal(before, (_config.Enabled, _config.VoiceChat));
        Assert.All(_windows.Windows.Values, w => Assert.False(w.Open));
        Assert.Equal(2, _commandsRun.Count(c => c == "/ekfirst"));
    }

    [Fact]
    public async Task Commands_ToggleWithoutEffect_AndWindowThatStaysShut_Fail()
    {
        Task<bool> Broken(string command) =>
            command is "/ektchat" or "/ekdata" ? Task.FromResult(true) : Process(command);

        var r = await RunPart("commands", process: Broken);

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("/ektchat did not flip", r.Detail);
        Assert.Contains($"/ekdata did not open {OwnedWindowIds.GameDataTools}", r.Detail);
    }

    [Fact]
    public async Task Alias_Missing_FailsAndNamesIt()
    {
        var r = await RunPart("alias");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("/echokraut is not registered", r.Detail);

        _registered.Add(UiStage.Alias);
        Assert.Equal(SelfTestOutcome.Pass, (await RunPart("alias")).Outcome);
    }

    // ── Backend tab ────────────────────────────────────────────────────────

    private bool _ekLocalExpanded;

    /// <summary>
    /// The Backend tab: <paramref name="contentForOpening"/> (per opening, 1-based) is what the collapsible
    /// EchokrauTTS local section shows while expanded; the toggle step flips it like the header button.
    /// </summary>
    private void BackendTab(Func<int, List<string>> contentForOpening, bool keepsExpandedOnReopen = true)
    {
        var config = _windows[OwnedWindowIds.Config];
        var openings = 0;
        void Render() => config.Texts =
            [$"{(_ekLocalExpanded ? "[-]" : "[+]")} EchokrauTTS local instance", .. _ekLocalExpanded ? contentForOpening(openings) : []];
        config.Steps["tab:settings/backend"] = () =>
        {
            openings++;
            if (!keepsExpandedOnReopen && openings > 1) _ekLocalExpanded = false;
            Render();
        };
        config.Steps["section:ek-local:toggle"] = () => { _ekLocalExpanded = !_ekLocalExpanded; Render(); };
    }

    [Fact]
    public async Task BackendReopen_SameLabels_Pass_AndFoldsTheSectionBack()
    {
        BackendTab(_ => ["Reinstall", "Start", "Engine"]);

        var r = await RunPart("backend-reopen");

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.False(_ekLocalExpanded);
    }

    [Fact]
    public async Task BackendReopen_SectionLostAfterReopen_AndForeignEngineOption_Fail()
    {
        BackendTab(n => n == 1
            ? ["Reinstall", "Start"]
            : ["Reinstall", "Pocket TTS: model size"]);

        var r = await RunPart("backend-reopen");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("lost 'Start'", r.Detail);
        Assert.Contains("'Pocket TTS: model size' shown for engine xtts", r.Detail);
    }

    [Fact]
    public async Task BackendReopen_OmniVoiceStepsMissingForEngineOmniVoice_Fails()
    {
        _config.EchokrauTts.TtsEngine = "omnivoice";
        BackendTab(_ => ["Reinstall", "Start"]);

        var r = await RunPart("backend-reopen");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("'OmniVoice: diffusion steps' missing for engine omnivoice", r.Detail);
    }

    [Fact]
    public async Task BackendReopen_OmniVoiceStepsShownForAnotherEngine_Fails()
    {
        BackendTab(_ => ["Reinstall", "Start", "OmniVoice: diffusion steps"]);

        var r = await RunPart("backend-reopen");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("'OmniVoice: diffusion steps' shown for engine xtts", r.Detail);
    }

    [Fact]
    public async Task BackendReopen_OmniVoiceStepsShownForEngineOmniVoice_Pass()
    {
        _config.EchokrauTts.TtsEngine = "omnivoice";
        BackendTab(_ => ["Reinstall", "Start", "OmniVoice: diffusion steps"]);

        var r = await RunPart("backend-reopen");

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
    }

    [Fact]
    public async Task BackendReopen_SectionCollapsedAfterReopen_Fails()
    {
        BackendTab(_ => ["Reinstall"], keepsExpandedOnReopen: false);

        var r = await RunPart("backend-reopen");

        Assert.Contains("local section collapsed again after close + reopen", r.Detail);
    }

    [Fact]
    public async Task BackendReopen_RemoteSectionInLocalMode_Fails()
    {
        BackendTab(_ => ["Reinstall", "[+] EchokrauTTS remote connection"]);

        var r = await RunPart("backend-reopen");

        Assert.Contains("remote section 'EchokrauTTS remote connection' shown in Local mode", r.Detail);
    }

    // ── wizard ─────────────────────────────────────────────────────────────

    private void Wizard(string testResult)
    {
        var w = _windows[OwnedWindowIds.FirstTime];
        w.Texts = ["Welcome to Echokraut!", "AllTalk", "EchokrauTTS", "Remote Server", "Test"];
        w.Steps["back"] = _wizard.Back;
        w.Steps["test-connection"] = () =>
        {
            var result = _wizard.TestConnectionAsync().GetAwaiter().GetResult();
            w.Texts.Add(result.Success ? "Connection successful" : $"Error: {result.Message}");
        };
    }

    [Fact]
    public async Task Wizard_FailedConnectionTest_FailsAndPutsTheModeBack()
    {
        Wizard("refused");
        _backend.Setup(b => b.CheckReady(It.IsAny<EKEventId>())).ReturnsAsync("refused");

        var r = await RunPart("wizard");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("test connection: Error: refused", r.Detail);
        Assert.Equal(AlltalkInstanceType.Local, _config.EchokrauTts.InstanceType);
        Assert.False(_config.FirstTime);
        Assert.False(_windows[OwnedWindowIds.FirstTime].Open);
    }

    [Fact]
    public async Task Wizard_ReadyBackend_ReachesTheSummary_ModeBack()
    {
        Wizard("Ready");
        _backend.Setup(b => b.CheckReady(It.IsAny<EKEventId>())).ReturnsAsync("Ready");
        _windows[OwnedWindowIds.FirstTime].Texts.Add("Engine: EchokrauTTS");

        var r = await RunPart("wizard");

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal(AlltalkInstanceType.Local, _config.EchokrauTts.InstanceType);
    }

    // ── clamp ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Clamp_WindowThatCanBePushedOff_FailsWithItsId()
    {
        _windows[OwnedWindowIds.GameDataTools].Clamps = false;

        var r = await RunPart("clamp");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains(OwnedWindowIds.GameDataTools, r.Detail);
        Assert.DoesNotContain(OwnedWindowIds.Config + " at", r.Detail);
        // Each window goes back where it was.
        Assert.Equal(new Vector2(100, 100), _windows[OwnedWindowIds.Config].Position);
    }

    [Fact]
    public async Task Clamp_AllClamped_Pass()
    {
        Assert.Equal(SelfTestOutcome.Pass, (await RunPart("clamp")).Outcome);
    }

    // ── sweep + loc ────────────────────────────────────────────────────────

    [Fact]
    public async Task Sweep_StepThatClosesItsWindow_FailsAndLocSeesItsTexts()
    {
        var config = _windows[OwnedWindowIds.Config];
        config.Texts = ["General", "Logs"];
        config.Steps["tab:logs"] = () => { };
        config.Steps["tab:x"] = () => config.Open = false;
        _windows[OwnedWindowIds.VoiceClipManager].Steps["tab:npcs"] = () => { };
        _windows[OwnedWindowIds.GameDataTools].Steps["dropdown:a:open"] = () => { };
        _language = ClientLanguage.German;
        var state = OnlyPart("sweep");
        state.StageResults.RemoveAll(r => r.Id == UiStage.PartId("loc"));

        var sweep = await RunPart("sweep", state);
        var loc = state.ResultOf(UiStage.PartId("loc"))!;

        Assert.Equal(SelfTestOutcome.Fail, sweep.Outcome);
        Assert.Contains($"{OwnedWindowIds.Config} closed after tab:x", sweep.Detail);
        Assert.Equal(SelfTestOutcome.Fail, loc.Outcome);
        Assert.Contains("'General' (translation 'Allgemein' not used)", loc.Detail);
    }

    // Run 20261205: the Logs tab showed EchokrauTtsBackend's log message "Done", the English key of "Fertig".
    [Fact]
    public async Task Sweep_LogRowEqualToAnEnglishKey_IsNoFallbackForPartLoc()
    {
        var config = _windows[OwnedWindowIds.Config];
        config.Items = () =>
        [
            new OwnedWindowText("Allgemein", 300, 50, false, 0, 0),
            new OwnedWindowText("Done", 300, 50, false, 0, 24, Verbatim: true),
        ];
        config.Steps["tab:logs"] = () => { };
        _language = ClientLanguage.German;
        var state = OnlyPart("sweep");
        state.StageResults.RemoveAll(r => r.Id == UiStage.PartId("loc"));

        await RunPart("sweep", state);
        var loc = state.ResultOf(UiStage.PartId("loc"))!;

        Assert.Equal(SelfTestOutcome.Pass, loc.Outcome);
    }

    [Fact]
    public async Task Loc_EnglishClient_Skips()
    {
        Assert.Equal(SelfTestOutcome.Skipped, (await RunPart("loc")).Outcome);
    }

    // ── changelog ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Changelog_Start_ArmsThePreviousVersionAndTouches_NoReload_PutsItBack()
    {
        var state = OnlyPart("changelog");

        var r = await RunPart("changelog", state);

        Assert.True(_touched);
        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("No reload", r.Detail);
        Assert.Equal(Version, _config.LastSeenChangelogVersion);
        Assert.DoesNotContain(UiStage.ChangelogMark, state.Marks.Keys);
    }

    [Fact]
    public async Task Changelog_AfterFirstReload_ReadsIt_MovesTheMarkerAndReloadsAgain()
    {
        var state = OnlyPart("changelog");
        state.Marks[UiStage.ChangelogMark] = "armed";
        state.Marks[UiStage.ChangelogLastSeenMark] = Version;
        _config.LastSeenChangelogVersion = "0.19.3.2";
        var popup = _windows[OwnedWindowIds.Changelog];
        popup.Open = true;
        popup.Texts = ["What's New", $"Echokraut {Version}"];
        popup.Steps["read"] = () => { _changelog.MarkAllSeen(); popup.Open = false; };

        var r = await RunPart("changelog", state);

        Assert.True(_touched);
        Assert.Equal(Version, _config.LastSeenChangelogVersion);
        Assert.False(popup.Open);
        // Only the missing reload fails it: title, version, the one unseen entry and "read" were all right.
        Assert.DoesNotContain("First reload", r.Detail);
    }

    private static E2eState AfterSecondReload(string firstProblems = "")
    {
        var state = OnlyPart("changelog");
        state.Marks[UiStage.ChangelogMark] = "read";
        state.Marks["ui-changelog-problems"] = firstProblems;
        state.Marks[UiStage.ChangelogLastSeenMark] = Version;
        return state;
    }

    [Fact]
    public async Task Changelog_AfterSecondReload_NothingOpens_Pass_MarksGone()
    {
        var state = AfterSecondReload();

        var r = await RunPart("changelog", state);

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.DoesNotContain(UiStage.ChangelogMark, state.Marks.Keys);
        Assert.False(_touched);
    }

    [Fact]
    public async Task Changelog_AfterSecondReload_PopupAgain_OrEarlierProblem_Fail()
    {
        _windows[OwnedWindowIds.Changelog].Open = true;

        var r = await RunPart("changelog", AfterSecondReload("version 'Echokraut 0.19.3.3' not in the title bar"));

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("not in the title bar", r.Detail);
        Assert.Contains($"{OwnedWindowIds.Changelog} opened again", r.Detail);
    }

    // ── OmniVoice steps (R2b) ──────────────────────────────────────────────

    private readonly RemoteUrlsData _urls = new() { InstallerVersion = "ELI-1.3.4.0" };
    private int? _active = 16;
    private bool _stepsOpen;
    private bool _engineOpen;
    private bool _scrolledToEnd;
    private int _shownOptions = 3;
    private Func<string, OwnedWindowText, OwnedWindowText> _tweak = (_, t) => t;

    /// <summary>Engine omnivoice running with <see cref="_active"/> steps; catalog omnivoice first, then xtts.</summary>
    private void OmniVoice()
    {
        _config.EchokrauTts.TtsEngine = "omnivoice";
        _config.EchokrauTts.OmniVoiceSteps = 16;
        _config.InstalledInstallerVersion = "ELI-1.3.4.0";
        _remoteUrls.Setup(r => r.Urls).Returns(_urls);
        _ek.Setup(e => e.InstanceRunning).Returns(() => _active != null);
        _ek.Setup(e => e.ActiveOmniVoiceSteps).Returns(() => _active);
        _ek.Setup(e => e.AvailableEngines).Returns(new List<TtsEngineInfo>
        {
            new() { Id = "omnivoice", Name = "OmniVoice" }, new() { Id = "xtts", Name = "XTTS" },
        });
        var config = _windows[OwnedWindowIds.Config];
        config.Steps["tab:settings/backend"] = () => { };
        config.Steps["section:ek-local:toggle"] = () => _ekLocalExpanded = !_ekLocalExpanded;
        config.Steps[NativeConfigWindow.ScrollEndStep] = () => _scrolledToEnd = true;
        config.Steps[NativeConfigWindow.ScrollStartStep] = () => _scrolledToEnd = false;
        config.Steps["dropdown:omnivoice-steps:open"] = () => _stepsOpen = true;
        config.Steps["dropdown:omnivoice-steps:close"] = () => _stepsOpen = false;
        config.Steps["dropdown:engine:open"] = () => _engineOpen = true;
        config.Steps["dropdown:engine:close"] = () => _engineOpen = false;
        config.Items = () => Rows(_ekLocalExpanded ? "[-]" : "[+]", _ekLocalExpanded);
        var wizard = _windows[OwnedWindowIds.FirstTime];
        wizard.Steps[NativeFirstTimeWindow.ScrollEndStep] = () => _scrolledToEnd = true;
        wizard.Steps[NativeFirstTimeWindow.ScrollStartStep] = () => _scrolledToEnd = false;
        wizard.Steps["dropdown:omnivoice-steps:open"] = () => _stepsOpen = true;
        wizard.Steps["dropdown:omnivoice-steps:close"] = () => _stepsOpen = false;
        wizard.Steps["dropdown:engine:open"] = () => _engineOpen = true;
        wizard.Steps["dropdown:engine:close"] = () => _engineOpen = false;
        wizard.Items = () => Rows(null, _wizard.Step == 1 && _config.EchokrauTts.InstanceType == AlltalkInstanceType.Local);
    }

    /// <summary>What the window draws, in the current plugin language, 24 px rows, everything inside the scroll area.</summary>
    /// <param name="headerMark">Backend tab: the local section header's mark; null = the wizard (no header).</param>
    private List<OwnedWindowText> Rows(string? headerMark, bool local)
    {
        var rows = new List<string>();
        if (headerMark != null) rows.Add($"{headerMark} {Echokraut.Localization.Loc.S("EchokrauTTS local instance")}");
        if (local)
        {
            var engines = TtsEngineAvailability.ForConfig(_ek.Object.AvailableEngines, _config.EchokrauTts, null, null,
                listUnavailable: headerMark != null, Echokraut.Localization.Loc.S);
            rows.Add(TtsEngineAvailability.LabelFor(engines, _config.EchokrauTts.TtsBackendArg));
            rows.Add(Echokraut.Localization.Loc.S("OmniVoice: diffusion steps"));
            var options = OmniVoiceStepsText.Options(Echokraut.Localization.Loc.S);
            rows.Add(PocketOptionLabels.LabelOf(options, _config.EchokrauTts.OmniVoiceStepsEffective));
            var status = OmniVoiceStepsText.Status(_config.EchokrauTts.OmniVoiceStepsEffective, _active, _active != null,
                _config.InstalledInstallerVersion, Echokraut.Localization.Loc.S);
            if (status.Length > 0) rows.Add(status);
            rows.Add(Echokraut.Localization.Loc.S("Reinstall"));
            if (_stepsOpen) rows.AddRange(options.Take(_shownOptions).Select(o => o.Label));
            if (_engineOpen) rows.AddRange(engines.Select(o => o.Label));
        }
        return rows.Select((text, i) => _tweak(text, new OwnedWindowText(text, 400, 120, false, 10, 100 + i * 24, 20, 20))).ToList();
    }

    [Fact]
    public async Task OmniVoiceSteps_AllShownInFull_PassInEveryLanguage_AndPutsEverythingBack()
    {
        OmniVoice();

        var r = await RunPart("omnivoice-steps");

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Contains("English (client), French, Japanese", r.Detail);
        Assert.Contains("status 'Running with 16 diffusion steps'", r.Detail);
        Assert.False(_ekLocalExpanded);
        Assert.False(_scrolledToEnd);
        Assert.Equal(AlltalkInstanceType.Local, _config.EchokrauTts.InstanceType);
        Assert.Equal(TTSBackends.EchokrauTTS, _config.BackendSelection);
        Assert.Equal(Dalamud.Game.ClientLanguage.English, Echokraut.Localization.Loc.Language);
    }

    // Run 20261204-184819: the French round's "Dialogue" (same word as the English key) failed part loc in a German client.
    [Fact]
    public async Task OmniVoiceSteps_TextsOfTheFrenchRound_DoNotCountAsEnglishInPartLoc()
    {
        OmniVoice();
        var wizard = _windows[OwnedWindowIds.FirstTime];
        var rows = wizard.Items!;
        wizard.Items = () => [.. rows(), new OwnedWindowText(Echokraut.Localization.Loc.S("Dialogue"), 200, 80, false, 600, 900, 20, 20)];
        _language = ClientLanguage.German;
        var state = OnlyPart("omnivoice-steps");
        state.StageResults.RemoveAll(r => r.Id == UiStage.PartId("loc"));

        using (Echokraut.Localization.Loc.Override(ClientLanguage.German))
            await RunPart("omnivoice-steps", state);
        var loc = state.ResultOf(UiStage.PartId("loc"))!;

        Assert.Equal(SelfTestOutcome.Pass, loc.Outcome);
    }

    [Fact]
    public async Task OmniVoiceSteps_StatusCutBelowTheScrollArea_FailsInBothWindows()
    {
        OmniVoice();
        _tweak = (text, t) => text.StartsWith("Running with", StringComparison.Ordinal) ? t with { InClip = false } : t;

        var r = await RunPart("omnivoice-steps");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("English (client): Backend tab: 'Running with 16 diffusion steps' at (10,", r.Detail);
        Assert.Contains("English (client): wizard: 'Running with 16 diffusion steps' at (10,", r.Detail);
    }

    [Fact]
    public async Task OmniVoiceSteps_TwoLineStatusInAOneLineNode_Fails()
    {
        OmniVoice();
        _tweak = (text, t) => text.StartsWith("Running with", StringComparison.Ordinal) ? t with { Wraps = true, DrawHeight = 40 } : t;

        var r = await RunPart("omnivoice-steps");

        Assert.Contains("'Running with 16 diffusion steps' cut off (40 px high text in 20 px)", r.Detail);
    }

    [Fact]
    public async Task OmniVoiceSteps_DropdownShowsOnlyTwoOptions_Fails()
    {
        OmniVoice();
        _shownOptions = 2;

        var r = await RunPart("omnivoice-steps");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("Backend tab steps dropdown: 2 of 3 options shown, missing '32 - slowest, marginally better'", r.Detail);
    }

    [Fact]
    public async Task OmniVoiceSteps_EngineNotRunning_ExpectsTheStatusLineHidden()
    {
        OmniVoice();
        _active = null;

        var r = await RunPart("omnivoice-steps");

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Contains("status line hidden", r.Detail);
    }

    [Fact]
    public async Task OmniVoiceSteps_OtherEngine_IsSkipped()
    {
        var r = await RunPart("omnivoice-steps");

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Contains("active engine is xtts, not omnivoice", r.Detail);
    }

    // ── mixed state 2 ───────────────────────────────────────────────────────

    /// <summary>The service's rule for an old installer: persist, log Info "not restarting", no restart.</summary>
    private void OldInstallerKeepsRunning() =>
        _ek.Setup(e => e.SetOmniVoiceSteps(It.IsAny<int>())).Callback((int s) =>
        {
            _config.EchokrauTts.OmniVoiceSteps = s;
            _backendLog.Add(new LogMessage
            {
                Type = Echotools.Logging.Enums.LogType.Info, Method = "SetOmniVoiceSteps",
                Message = $"OmniVoice steps set to {s}; not restarting: installer {_config.InstalledInstallerVersion} " +
                          $"(remote {_urls.InstallerVersion}) does not pass it before 1.3.4.0",
                EventId = new EchoEventId(0, Echotools.Logging.Enums.TextSource.Backend),
            });
        });

    [Fact]
    public async Task OldInstaller_NoRestart_MismatchShown_Pass_AndEverythingPutBack()
    {
        OmniVoice();
        OldInstallerKeepsRunning();
        var state = OnlyPart("omnivoice-old-installer");

        var r = await RunPart("omnivoice-old-installer", state);

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Contains("steps 8 saved", r.Detail);
        _ek.Verify(e => e.SetOmniVoiceSteps(8), Times.Once);
        Assert.Equal(16, _config.EchokrauTts.OmniVoiceSteps);
        Assert.Equal("ELI-1.3.4.0", _config.InstalledInstallerVersion);
        Assert.Equal("ELI-1.3.4.0", _urls.InstallerVersion);
        Assert.DoesNotContain(UiStage.OmniVoiceStepsMark, state.Marks.Keys);
        Assert.DoesNotContain(UiStage.OmniVoiceRemoteInstallerMark, state.Marks.Keys);
        Assert.Empty(state.TouchedOptions);
    }

    [Fact]
    public async Task OldInstaller_ServiceRestarts_FailsWithEverySignal_AndStillPutsBack()
    {
        OmniVoice();
        var starting = false;
        _ek.Setup(e => e.InstanceStarting).Returns(() => starting);
        _ek.Setup(e => e.SetOmniVoiceSteps(It.IsAny<int>())).Callback((int s) =>
        {
            _config.EchokrauTts.OmniVoiceSteps = s;
            starting = true;
            _wrapperLog.Lines.Add("Mode: start | ttsBackend=omnivoice | omnivoiceSteps=8");
            _backendLog.Add(new LogMessage { Type = Echotools.Logging.Enums.LogType.Info, Method = "m",
                Message = "Restarting local instance: OmniVoice steps set to 8",
                EventId = new EchoEventId(0, Echotools.Logging.Enums.TextSource.Backend) });
        });

        var r = await RunPart("omnivoice-old-installer");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("instead of 'not restarting'", r.Detail);
        Assert.Contains("engine was starting (restarted)", r.Detail);
        Assert.Contains("1 new installer Mode line(s) (restarted)", r.Detail);
        Assert.Equal(16, _config.EchokrauTts.OmniVoiceSteps);
        Assert.Equal("ELI-1.3.4.0", _config.InstalledInstallerVersion);
        Assert.Equal("ELI-1.3.4.0", _urls.InstallerVersion);
    }

    [Fact]
    public async Task OldInstaller_RestartedStage_PutsBackFromTheMarksFirst()
    {
        OmniVoice();
        _config.EchokrauTts.TtsEngine = "xtts";
        _config.EchokrauTts.OmniVoiceSteps = 8;
        _config.InstalledInstallerVersion = UiStage.OldInstallerVersion;
        _urls.InstallerVersion = UiStage.OldInstallerVersion;
        var state = OnlyPart("omnivoice-old-installer");
        state.Marks[UiStage.OmniVoiceStepsMark] = "32";
        state.Marks[UiStage.OmniVoiceRemoteInstallerMark] = "ELI-1.3.4.0";
        state.TouchedOptions[nameof(Configuration.InstalledInstallerVersion)] = "\"ELI-1.3.4.0\"";

        var r = await RunPart("omnivoice-old-installer", state);

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Equal(32, _config.EchokrauTts.OmniVoiceSteps);
        Assert.Equal("ELI-1.3.4.0", _config.InstalledInstallerVersion);
        Assert.Equal("ELI-1.3.4.0", _urls.InstallerVersion);
        Assert.Empty(state.Marks.Keys.Where(k => k.StartsWith("ui-omnivoice", StringComparison.Ordinal)));
        Assert.Empty(state.TouchedOptions);
    }

    [Fact]
    public async Task OldInstaller_EngineNotRunning_Fails_WithoutChangingAnything()
    {
        OmniVoice();
        _active = null;

        var r = await RunPart("omnivoice-old-installer");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("engine not running with known steps", r.Detail);
        _ek.Verify(e => e.SetOmniVoiceSteps(It.IsAny<int>()), Times.Never);
        Assert.Equal("ELI-1.3.4.0", _config.InstalledInstallerVersion);
    }

    [Fact]
    public async Task OmniVoiceSteps_BackendTabEngineDropdownNotOmniVoiceFirst_Fails()
    {
        OmniVoice();
        // The opened list (rows after "Reinstall") starts with something other than OmniVoice.
        _tweak = (text, t) => _engineOpen && t.ScreenY > 230 && text.StartsWith("OmniVoice", StringComparison.Ordinal) ? t with { Text = "something else" } : t;

        var r = await RunPart("omnivoice-steps");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("Backend tab engine dropdown:", r.Detail);
    }

    [Fact]
    public async Task OmniVoiceSteps_RemoteMode_IsSkipped()
    {
        OmniVoice();
        _config.EchokrauTts.InstanceType = AlltalkInstanceType.Remote;

        var r = await RunPart("omnivoice-steps");

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Contains("EchokrauTTS is not in Local mode", r.Detail);
    }

    [Fact]
    public async Task OmniVoiceSteps_AllTalkBackend_IsSkipped()
    {
        OmniVoice();
        _config.BackendSelection = TTSBackends.Alltalk;

        var r = await RunPart("omnivoice-old-installer");

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Contains("backend is not EchokrauTTS", r.Detail);
        _ek.Verify(e => e.SetOmniVoiceSteps(It.IsAny<int>()), Times.Never);
    }

    // -- recycled Voices list --

    private static List<EchokrautVoice> Voices(int count) =>
        Enumerable.Range(0, count).Select(i => new EchokrautVoice { voiceName = $"Voice{i:000}" }).ToList();

    /// <summary>The config window on the Voices tab with a fake recycled list showing the names of its visible rows.</summary>
    private FakeWindows.FakeList VoicesWindow(int total, int visible, string? narrator = null)
    {
        _voiceList = Voices(total);
        var window = _windows[OwnedWindowIds.Config];
        window.Steps["tab:voices"] = () => { };
        var list = window.List("voices", total, visible);
        window.Items = () => _voiceList.Skip(list.First).Take(list.Visible)
            .Select((v, i) => new OwnedWindowText(v.VoiceName == narrator ? $"{v.VoiceName} (Narrator)" : v.VoiceName, 200, 60, false, 0, i * 28))
            .ToList();
        return list;
    }

    private async Task<(string? Summary, List<string> Problems)> WalkVoices(int atLeast)
    {
        var problems = new List<string>();
        var summary = await Stage("x.dll").VoiceListWalkAsync(OwnedWindowIds.Config, "tab:voices", atLeast, problems, CancellationToken.None);
        return (summary, problems);
    }

    [Fact]
    public async Task VoiceListWalk_150RowsWalkedToTheEndAndBack_NoProblem()
    {
        var list = VoicesWindow(150, 10, narrator: "Voice149");

        var (summary, problems) = await WalkVoices(101);

        Assert.Empty(problems);
        Assert.Equal("voices 150 rows, end at row 140 (10 visible)", summary);
        Assert.Equal(0, list.First);
        Assert.False(_windows[OwnedWindowIds.Config].Open);
    }

    [Fact]
    public async Task VoiceListWalk_FewerRowsThanRequired_IsAProblem()
    {
        VoicesWindow(50, 10);

        var (_, problems) = await WalkVoices(101);

        var problem = Assert.Single(problems);
        Assert.Contains("counts 50 rows, expected at least 101", problem);
    }

    [Fact]
    public async Task VoiceListWalk_EndStepThatDoesNotScroll_IsAProblem()
    {
        VoicesWindow(150, 10);
        _windows[OwnedWindowIds.Config].Steps["list:voices:end"] = () => { };

        var (_, problems) = await WalkVoices(101);

        var problem = Assert.Single(problems);
        Assert.Contains("at the end the first visible row is 0, expected 140", problem);
        Assert.Contains("the last row's name is not shown at the end", problem);
    }

    [Fact]
    public async Task VoiceListWalk_GameVoiceSectionExpanded_FoldedForTheWalkAndExpandedAgain()
    {
        var list = VoicesWindow(150, 10);
        var window = _windows[OwnedWindowIds.Config];
        var expanded = true;
        var rows = window.Items!;
        var toggles = 0;
        window.Steps[NativeConfigWindow.GameVoiceToggleStep] = () => { expanded = !expanded; toggles++; };
        // Expanded, the section hides the voice list: only its header is shown.
        window.Items = () => expanded ? [new OwnedWindowText("[-] Game voice reference", 200, 60, false)] : rows();
        window.Controls = () => expanded ? [] : [list.Control("voices")];

        var (_, problems) = await WalkVoices(101);

        Assert.Empty(problems);
        Assert.True(expanded);
        Assert.Equal(2, toggles);
    }

    [Fact]
    public async Task TypeAndCount_ListReportsTheOldTotalFirst_ReturnsTheNewTotal()
    {
        var window = _windows[OwnedWindowIds.Config];
        window.Steps["type:voice-search=Voice01"] = () => { };
        var probes = 0;
        window.Controls = () =>
        {
            probes++;
            var total = probes <= 3 ? 150 : 10;
            return [new OwnedWindowControl("voices", OwnedWindowControlKind.List, [], null, 0, total, 10)];
        };

        var (total, error) = await Stage("x.dll").TypeAndCountAsync(OwnedWindowIds.Config, "voice-search", "voices", "Voice01", 10, CancellationToken.None);

        Assert.Null(error);
        Assert.Equal(10, total);
    }

    [Fact]
    public async Task TypeAndCount_ListNeverReachesTheExpectedTotal_ReturnsWhatItShows()
    {
        var window = _windows[OwnedWindowIds.Config];
        window.Steps["type:voice-search=zz"] = () => { };
        window.Controls = () => [new OwnedWindowControl("voices", OwnedWindowControlKind.List, [], null, 0, 150, 10)];

        var (total, error) = await Stage("x.dll").TypeAndCountAsync(OwnedWindowIds.Config, "voice-search", "voices", "zz", 0, CancellationToken.None);

        Assert.Null(error);
        Assert.Equal(150, total);
    }
}
