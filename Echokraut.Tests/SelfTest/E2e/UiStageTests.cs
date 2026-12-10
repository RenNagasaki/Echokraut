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
        voices: () => _voiceList, time: _time,
        seed: new E2eListSeed(new Mock<IDatabaseService>().Object, new Mock<INpcDataService>().Object, _backend.Object),
        voiceKey: () => "voice-a", phoneticOriginals: () => _phonetics, npcHeaders: () => _headers);

    private IReadOnlyList<string> _phonetics = [];
    private IReadOnlyList<string> _headers = [];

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
        ["commands", "alias", "backend-reopen", "engine-dropdown", "omnivoice-steps", "omnivoice-old-installer", "wizard", "gv-detail-first-tab", "sweep", "clamp", "loc", "lang", "changelog", "controls", "lists", "reopen-lists", "search"];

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

    [Fact]
    public async Task Sweep_GameVoiceCharacters_ItsFirstRowOpensTheDetail_WhichIsSweptAndClosed()
    {
        _windows[OwnedWindowIds.Config].Steps["tab:logs"] = () => { };
        _windows[OwnedWindowIds.VoiceClipManager].Steps["tab:npcs"] = () => { };
        _windows[OwnedWindowIds.GameDataTools].Steps["dropdown:a:open"] = () => { };
        var list = _windows[OwnedWindowIds.GameVoiceCharacters];
        var detail = _windows[OwnedWindowIds.GameVoiceCharacterDetail];
        var characters = list.List("characters", 30, 12);
        list.Steps["detail:characters:open-first"] = () => detail.Open = true;
        var tokens = detail.List("tokens", 40, 10);
        detail.Steps["tab:tokens"] = () => { };
        var state = OnlyPart("sweep");

        var sweep = await RunPart("sweep", state);

        Assert.Equal(SelfTestOutcome.Pass, sweep.Outcome);
        // 3 windows with one step each, list end/start + open-first, detail end/start + tab; then both closed.
        Assert.StartsWith("9 steps over 4 windows + details", sweep.Detail);
        Assert.Equal((0, 0), (characters.First, tokens.First));
        Assert.False(list.Open);
        Assert.False(detail.Open);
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

    // -- generalized list walks, clips, logs, full text --

    private static E2eContext Ctx(E2eState? state = null) => new(state ?? E2eStateStoreTests.State(), () => { }, _ => { });

    private static List<string> Names(string prefix, int count) =>
        Enumerable.Range(0, count).Select(i => $"{prefix}{i:000}").ToList();

    /// <summary>The config window on the Phonetics tab with a recycled list drawing <paramref name="rows"/> (its order).</summary>
    private FakeWindows.FakeList PhoneticsWindow(IReadOnlyList<string> rows, int visible, Func<IReadOnlyList<string>, IReadOnlyList<string>>? draw = null)
    {
        var window = _windows[OwnedWindowIds.Config];
        window.Steps["tab:phonetics"] = () => { };
        var list = window.List("phonetics", rows.Count, visible);
        window.Items = () => list.Rows(draw?.Invoke(rows) ?? rows);
        return list;
    }

    private async Task<(string? Summary, List<string> Problems)> Walk(string window, string? tab, string list, int atLeast,
        (string, string)? expected, int endAttempts = 1)
    {
        var problems = new List<string>();
        var summary = await Stage("x.dll").ListWalkAsync(window, tab, list, atLeast, expected, problems, CancellationToken.None, endAttempts);
        return (summary, problems);
    }

    [Fact]
    public async Task ListWalk_130RowsWith12Visible_WalkedToTheEndAndBackWithNames_NoProblem()
    {
        var names = Names("EkE2Elist", 130);
        var list = PhoneticsWindow(names, 12);

        var (summary, problems) = await Walk(OwnedWindowIds.Config, "tab:phonetics", "phonetics", 110, UiStage.Ends(names));

        Assert.Empty(problems);
        Assert.Equal("phonetics 130 rows, end at row 118 (12 visible)", summary);
        Assert.Equal(0, list.First);
        Assert.False(_windows[OwnedWindowIds.Config].Open);
    }

    [Fact]
    public async Task ListWalk_LastNameNotDrawnAtTheEnd_IsAProblem()
    {
        var names = Names("EkE2Elist", 130);
        PhoneticsWindow(names, 12, draw: rows => [.. rows.Take(rows.Count - 1), "something else"]);

        var (_, problems) = await Walk(OwnedWindowIds.Config, "tab:phonetics", "phonetics", 110, UiStage.Ends(names));

        var problem = Assert.Single(problems);
        Assert.Equal("phonetics (first 'EkE2Elist000', last 'EkE2Elist129'): the last row's name is not shown at the end", problem);
    }

    [Fact]
    public async Task ListWalk_WithoutNames_JudgesOnlyTheRows()
    {
        var window = _windows[OwnedWindowIds.Config];
        window.Steps["tab:logs/None"] = () => { };
        window.List("logs/None", 40, 18);

        var (summary, problems) = await Walk(OwnedWindowIds.Config, "tab:logs/None", "logs/None", 1, null);

        Assert.Empty(problems);
        Assert.Equal("logs/None 40 rows, end at row 22 (18 visible)", summary);

        window.Steps["list:logs/None:end"] = () => { };
        (_, problems) = await Walk(OwnedWindowIds.Config, "tab:logs/None", "logs/None", 1, null);
        Assert.Equal(["logs/None: at the end the first visible row is 0, expected 22 (40 rows, 18 visible)"], problems);
    }

    [Fact]
    public void Ends_SortsOrdinalIgnoringCase_IndependentOfTheWindow()
    {
        Assert.Equal(("A", "b"), UiStage.Ends(["b", "a2", "A"]));
        Assert.Null(UiStage.Ends([]));
    }

    /// <summary>
    /// The General log tab: a list of <paramref name="total"/> entries, its first visible entry's full text in the popup,
    /// and the "always jump to bottom" value each end step saw.
    /// </summary>
    private (FakeWindows.FakeList List, List<bool> JumpSeen) LogsWindow(int total, int visible, string fullText = "10:15:02  OnUpdate  [3]\nVoice ready.")
    {
        var window = _windows[OwnedWindowIds.Config];
        window.Steps["tab:logs/None"] = () => { };
        var list = window.List("logs/None", total, visible);
        var jumpSeen = new List<bool>();
        window.Steps["list:logs/None:end"] = () =>
        {
            jumpSeen.Add(_config.GetLogSource(Echotools.Logging.Enums.TextSource.None).JumpToBottom);
            list.ScrollTo(int.MaxValue);
        };
        _windows.TextOpenFirst(OwnedWindowIds.Config, "logs", () => ("OnUpdate", fullText));
        return (list, jumpSeen);
    }

    private async Task<(string? Summary, List<string> Problems)> WalkLogs(E2eState state)
    {
        var problems = new List<string>();
        var summary = await Stage("x.dll").LogsWalkAsync(Ctx(state), problems, CancellationToken.None);
        return (summary, problems);
    }

    [Fact]
    public async Task LogsWalk_JumpToBottomOffForTheWalk_FullEntryShown_EverythingPutBack()
    {
        _config.GetLogSource(Echotools.Logging.Enums.TextSource.None).JumpToBottom = true;
        var (_, jumpSeen) = LogsWindow(40, 18);
        var state = E2eStateStoreTests.State();

        var (summary, problems) = await WalkLogs(state);

        Assert.Empty(problems);
        Assert.Equal("logs/None 40 rows, end at row 22 (18 visible)", summary);
        Assert.Equal([false], jumpSeen);
        Assert.True(_config.GetLogSource(Echotools.Logging.Enums.TextSource.None).JumpToBottom);
        Assert.Empty(state.TouchedOptions);
        Assert.False(_windows[OwnedWindowIds.TextView].Open);
    }

    [Fact]
    public async Task LogsWalk_NewLinesMoveTheEndAfterTheFirstEndStep_TheEndStepIsRetried()
    {
        var (list, jumpSeen) = LogsWindow(40, 18);
        var grows = 1;
        _windows[OwnedWindowIds.Config].Steps["list:logs/None:end"] = () =>
        {
            jumpSeen.Add(false);
            list.ScrollTo(int.MaxValue);
            // A new line arrives right after the step: the list's end moved before the stage reads it.
            if (grows-- > 0) list.Total += 5;
        };

        var (summary, problems) = await WalkLogs(E2eStateStoreTests.State());

        Assert.Empty(problems);
        Assert.Equal(2, jumpSeen.Count);
        Assert.Equal("logs/None 45 rows, end at row 27 (18 visible)", summary);
    }

    [Fact]
    public async Task LogsWalk_FullTextWithoutTheTimeLine_IsAProblem()
    {
        LogsWindow(40, 18, fullText: "OnUpdate\nVoice ready.");

        var (_, problems) = await WalkLogs(E2eStateStoreTests.State());

        Assert.Equal(["logs/None full text: first line 'OnUpdate' is not 'HH:mm:ss  Title'"], problems);
        Assert.False(_windows[OwnedWindowIds.TextView].Open);
    }

    private const string SeededNpc = "Echokraut Selftest 001";

    /// <summary>
    /// VCM with <paramref name="headers"/> NPCs; typing the seeded NPC's exact name leaves one header, whose first row
    /// opens the detail window: the seed's clips in its order, the first visible one's text in the popup.
    /// </summary>
    private (FakeWindows.FakeList Npcs, FakeWindows.FakeList Clips) VcmWindows(IReadOnlyList<string> headers,
        Func<int, string>? popupText = null, int searchResult = 1)
    {
        var vcm = _windows[OwnedWindowIds.VoiceClipManager];
        var npcs = vcm.List("npcs", headers.Count, 12);
        vcm.Steps["tab:npcs"] = () => { };
        vcm.Items = () => npcs.Rows(headers);
        vcm.OnOpen = () => npcs.Total = headers.Count;
        vcm.Steps[$"type:search={SeededNpc}"] = () => { npcs.Total = searchResult; npcs.ScrollTo(0); };
        var detail = _windows[OwnedWindowIds.VoiceClipDetail];
        vcm.Steps["tree:open-first-row"] = () => detail.Open = true;
        var texts = Enumerable.Range(1, E2eListSeed.DetailClips).Select(UiStage.SeededClipText).ToList();
        var clips = detail.List("clips", texts.Count, 14);
        detail.Items = () => clips.Rows(texts);
        _windows.TextOpenFirst(OwnedWindowIds.VoiceClipDetail, "clips",
            () => ($"{SeededNpc} - Main Scenario", popupText?.Invoke(clips.First) ?? texts[clips.First]));
        return (npcs, clips);
    }

    private async Task<(string? Summary, List<string> Problems)> WalkClips()
    {
        var problems = new List<string>();
        var summary = await Stage("x.dll").ClipsWalkAsync(problems, CancellationToken.None);
        return (summary, problems);
    }

    [Fact]
    public async Task ClipsWalk_SearchOpenWalkAndFullText_NoProblem_AllClosedAgain()
    {
        var (_, clips) = VcmWindows(Names("Npc", 121));

        var (summary, problems) = await WalkClips();

        Assert.Empty(problems);
        Assert.Equal("clips 110 rows, end at row 96 (14 visible)", summary);
        Assert.Equal(0, clips.First);
        Assert.All(new[] { OwnedWindowIds.VoiceClipManager, OwnedWindowIds.VoiceClipDetail, OwnedWindowIds.TextView },
            id => Assert.False(_windows[id].Open));
    }

    [Fact]
    public async Task ClipsWalk_PopupShowsAnotherText_IsAProblem()
    {
        VcmWindows(Names("Npc", 121), popupText: first => "[Game voice] " + UiStage.SeededClipText(first + 1));

        var (_, problems) = await WalkClips();

        Assert.Equal(["clips full text: the full-text window shows '[Game voice] Echokraut Selftest 001 line 001.' " +
                      "instead of 'Echokraut Selftest 001 line 001.'"], problems);
    }

    [Fact]
    public async Task ClipsWalk_PopupNeverOpens_IsAProblem()
    {
        VcmWindows(Names("Npc", 121));
        _windows[OwnedWindowIds.VoiceClipDetail].Steps["text:clips:open-first"] = () => { };

        var (_, problems) = await WalkClips();

        Assert.Equal(["clips full text: the full-text window did not open"], problems);
    }

    [Fact]
    public async Task ClipsWalk_SearchKeepsOtherNpcs_StopsBeforeOpeningARow()
    {
        VcmWindows(Names("Npc", 121), searchResult: 3);

        var (summary, problems) = await WalkClips();

        Assert.Null(summary);
        Assert.Equal([$"VCM search '{SeededNpc}' counts 3 NPCs instead of 1"], problems);
        Assert.False(_windows[OwnedWindowIds.VoiceClipDetail].Open);
    }

    // -- parts lists, reopen-lists and the quest filter on the List controls --

    private static string Header(string name) => $"{name}  |  Male  |  Hyur";

    /// <summary>Every seeded list as the windows draw it, with the oracles the stage reads; the seed already written.</summary>
    private void SeededWindows(Action<FakeWindows.FakeList>? questFilter = null)
    {
        _voiceList = Voices(150);
        _phonetics = [.. Enumerable.Range(1, E2eListSeed.Phonetics).Select(E2eListSeed.PhoneticOriginal), "abc"];
        _headers = [.. Enumerable.Range(1, E2eListSeed.Characters).Select(i => Header(E2eListSeed.CharacterName(i))), Header("Alphinaud")];
        var phonRows = _phonetics.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        var headerRows = _headers.OrderBy(h => h, StringComparer.OrdinalIgnoreCase).ToList();
        var voiceRows = _voiceList.Select(v => v.VoiceName).ToList();

        var config = _windows[OwnedWindowIds.Config];
        var tab = "";
        var voices = config.List("voices", voiceRows.Count, 10);
        var phonetics = config.List("phonetics", phonRows.Count, 12);
        var (logs, _) = LogsWindow(40, 18);
        config.Steps["tab:voices"] = () => tab = "voices";
        config.Steps["tab:phonetics"] = () => tab = "phonetics";
        config.Steps["tab:logs/None"] = () => tab = "logs";
        config.Items = () => tab switch
        {
            "voices" => voices.Rows(voiceRows),
            "phonetics" => phonetics.Rows(phonRows),
            _ => logs.Rows(Enumerable.Range(0, logs.Total).Select(i => $"10:15:{i % 60:00}").ToList()),
        };

        var (npcs, _) = VcmWindows(headerRows);
        var vcm = _windows[OwnedWindowIds.VoiceClipManager];
        vcm.Steps[$"type:search={UiStage.VcmTerm}"] = () => npcs.Total = 10;
        string[] questTypes = ["All", "Main Scenario", "Side Quest", "Event"];
        var selected = 0;
        vcm.Extra.Add(() => new OwnedWindowControl("quest-type", OwnedWindowControlKind.Pick, questTypes, questTypes[selected], 0, 3, -1));
        for (var i = 0; i < questTypes.Length; i++)
        {
            var index = i;
            vcm.Steps[$"pick:quest-type:{i}"] = () =>
            {
                selected = index;
                npcs.Total = index switch { 0 => headerRows.Count, 3 => 0, _ => E2eListSeed.CharactersOfType(index == 1 ? QuestType.MSQ : QuestType.SideQuest) };
                questFilter?.Invoke(npcs);
            };
        }
    }

    private static E2eState Seeded(string part)
    {
        var state = OnlyPart(part);
        state.Marks[UiStage.SeedMark] = "seeded";
        return state;
    }

    [Fact]
    public async Task Lists_EveryListWalkedFullTextsShownQuestFilterSplits_Pass()
    {
        SeededWindows();

        var r = await RunPart("lists", Seeded("lists"));

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Contains("voices 150 rows, end at row 140 (10 visible)", r.Detail);
        Assert.Contains("phonetics 111 rows, end at row 99 (12 visible)", r.Detail);
        Assert.Contains("npcs 121 rows, end at row 109 (12 visible)", r.Detail);
        Assert.Contains("clips 110 rows, end at row 96 (14 visible)", r.Detail);
        Assert.Contains("logs/None 40 rows, end at row 22 (18 visible)", r.Detail);
        Assert.All(_windows.Windows.Values, w => Assert.False(w.Open));
        Assert.True(_config.GetLogSource(Echotools.Logging.Enums.TextSource.None).JumpToBottom);
    }

    [Fact]
    public async Task Lists_QuestFilterThatKeepsEveryNpc_Fails()
    {
        SeededWindows(questFilter: npcs => npcs.Total = 121);

        var r = await RunPart("lists", Seeded("lists"));

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("filter 'Main Scenario': not filtered (121 of 121)", r.Detail);
        Assert.Contains("filter 'Side Quest': not filtered (121 of 121)", r.Detail);
    }

    // -- part gv-detail-first-tab --

    /// <summary>The detail as the first open shows it, and what tab 0 shows after switching away and back.</summary>
    private void GameVoiceDetailOpensWith(string[] first, string[]? afterSwitch = null)
    {
        var detail = _windows[OwnedWindowIds.GameVoiceCharacterDetail];
        _windows[OwnedWindowIds.GameVoiceCharacters].Steps["detail:characters:open-first"] = () =>
        {
            detail.Open = true;
            detail.Texts = [.. first];
        };
        detail.Steps["tab:npc-ids"] = () => detail.Texts = ["NPC ids"];
        detail.Steps["tab:character"] = () => detail.Texts = [.. afterSwitch ?? first];
    }

    private static readonly string[] TabZero = ["Character", "NPC ids", "Display name", "Comment", "Effective tokens: zada"];

    [Fact]
    public async Task GvDetailFirstTab_SameTextsAsAfterSwitching_Pass_AndTheOptInIsOffAgain()
    {
        GameVoiceDetailOpensWith(TabZero);

        var r = await RunPart("gv-detail-first-tab");

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal("The detail opened on its first tab with only that tab's texts ('Display name', 'Comment'), 5 text(s) as after switching tabs.", r.Detail);
        Assert.False(_config.GameVoiceReferenceEnabled);
        Assert.All(new[] { OwnedWindowIds.GameVoiceCharacters, OwnedWindowIds.GameVoiceCharacterDetail }, id => Assert.False(_windows[id].Open));
    }

    [Fact]
    public async Task GvDetailFirstTab_OtherTabsTextsAtTheFirstOpen_FailsNamingThem()
    {
        GameVoiceDetailOpensWith([.. TabZero, "Search NPC name", "zada", "No names."], afterSwitch: TabZero);

        var r = await RunPart("gv-detail-first-tab");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("At the first open the detail shows texts of other tabs on its first tab: 'Search NPC name', 'No names.', 'zada'.", r.Detail);
    }

    [Fact]
    public async Task GvDetailFirstTab_TabZeroTextMissing_Fails()
    {
        GameVoiceDetailOpensWith(["Display name", "Effective tokens: none"]);

        var r = await RunPart("gv-detail-first-tab");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("At the first open the detail does not show its first tab: 'Comment' missing.", r.Detail);
    }

    [Fact]
    public async Task GvDetailFirstTab_DetailNeverOpens_Fails()
    {
        _windows[OwnedWindowIds.GameVoiceCharacters].Steps["detail:characters:open-first"] = () => { };

        var r = await RunPart("gv-detail-first-tab");

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("detail:characters:open-first did not open EKGameVoiceCharacterDetail.", r.Detail);
        Assert.False(_config.GameVoiceReferenceEnabled);
    }

    [Fact]
    public async Task ReopenLists_EveryListCountsItsRows_Pass()
    {
        SeededWindows();

        var r = await RunPart("reopen-lists", Seeded("reopen-lists"));

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal("Reopened, every list shows its rows: voices 150 rows, phonetics 111 rows, npcs 121 rows.", r.Detail);
    }

    [Fact]
    public async Task ReopenLists_VcmKeepsTheSearchAndQuestFilterOfTheLastOpen_FailsWithIt()
    {
        SeededWindows();
        _windows[OwnedWindowIds.VoiceClipManager].OnOpen = () => { };

        var r = await RunPart("reopen-lists", Seeded("reopen-lists"));

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("npcs after reopening the window shows 40 rows, it has at least 120.", r.Detail);
    }

    [Fact]
    public async Task ReopenLists_PhoneticsEmptyAfterReopen_FailsWithIt()
    {
        SeededWindows();
        _windows[OwnedWindowIds.Config].Lists["phonetics"].Total = 0;

        var r = await RunPart("reopen-lists", Seeded("reopen-lists"));

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("phonetics after reopening the window shows no rows, it has at least 110.", r.Detail);
    }

    [Fact]
    public async Task Sweep_TextStep_PopupTextsSeen_PopupClosedAgain()
    {
        var config = _windows[OwnedWindowIds.Config];
        config.Steps["tab:logs"] = () => { };
        _windows.TextOpenFirst(OwnedWindowIds.Config, "logs", () => ("OnUpdate", "10:15:02  OnUpdate\nDone"));
        _windows[OwnedWindowIds.VoiceClipManager].Steps["tab:npcs"] = () => { };
        _windows[OwnedWindowIds.GameDataTools].Steps["dropdown:a:open"] = () => { };
        _windows[OwnedWindowIds.GameVoiceCharacters].Steps["list:characters:end"] = () => { };
        _language = ClientLanguage.German;
        var state = OnlyPart("sweep");
        state.StageResults.RemoveAll(r => r.Id == UiStage.PartId("loc"));

        var sweep = await RunPart("sweep", state);
        var loc = state.ResultOf(UiStage.PartId("loc"))!;

        Assert.Equal(SelfTestOutcome.Pass, sweep.Outcome);
        Assert.False(_windows[OwnedWindowIds.TextView].Open);
        // The popup's own label was read (English key in a German client); its body is data and never counts.
        Assert.Contains("'Full text' (translation", loc.Detail);
        Assert.DoesNotContain("'Done'", loc.Detail);
    }
}
