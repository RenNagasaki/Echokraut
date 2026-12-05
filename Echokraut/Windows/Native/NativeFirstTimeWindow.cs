using System.Linq;
using System;
using System.Numerics;
using Dalamud.Plugin.Services;
using Echokraut.DataClasses;
using Echotools.Logging.DataClasses;
using Echokraut.Enums;
using Echotools.Logging.Enums;
using Echokraut.Helper.Functional;
using Echokraut.Localization;
using Echokraut.Services;
using Echotools.UI.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;
using KamiToolKit.UI.Nodes.Layout;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

/// <summary>
/// Native first-time setup window with a step-by-step wizard.
/// Step 0: Welcome — choose Local/Remote/None.
/// Step 1: Configure — instance-specific settings + Back/Next.
/// Step 2: Finish — summary + I Understand button.
/// All nodes are created in OnSetup; visibility managed in OnUpdate.
/// The flow (step, choices, install, connection test, finish) lives in
/// <see cref="IFirstTimeWizardController"/>; this window only binds its nodes to it. Finishing raises
/// the controller's <c>Completed</c>, which <c>NativeWindowManager</c> handles (closes this window).
/// </summary>
public sealed unsafe class NativeFirstTimeWindow : NativeAddon, E2eUi.IE2eSweepable
{
    private readonly Configuration _config;
    private readonly IAlltalkInstanceService _alltalkInstance;
    private readonly IEchokrauTtsInstanceService _echokrauTtsInstance;
    private readonly IBackendService _backend;
    private readonly IFramework _framework;
    private readonly IBatchModeService _batchMode;
    private readonly IFirstTimeWizardController _wizard;

    // ── Step 0: Welcome ───────────────────────────────────────── ─────────
    private TextNode? _welcomeTitle;
    private TextNode? _welcomeDesc;
    private HorizontalLineNode? _welcomeSep;
    // Engine selector — sits above the Local/Remote/None mode buttons. Sets BackendSelection
    // (which engine); the mode buttons below then set the *active* engine's InstanceType.
    private TextNode? _engineLabel;
    private TextButtonNode? _engineAlltalkBtn;
    private TextButtonNode? _engineEkBtn;
    private HorizontalListNode? _engineRow;
    private HorizontalLineNode? _engineSep;
    private TextButtonNode? _choiceLocalBtn;
    private TextNode? _choiceLocalDesc;
    private TextButtonNode? _choiceRemoteBtn;
    private TextNode? _choiceRemoteDesc;
    private TextButtonNode? _choiceNoneBtn;
    private TextNode? _choiceNoneDesc;

    // ── Step 1: Configure ────────────────────────────────────────────────
    private TextButtonNode? _backButton1;
    private TextNode? _step1Title;
    private TextNode? _step1Subtitle;
    private HorizontalLineNode? _step1Sep;

    // Local instance nodes
    private NativeAlltalkBuilder.LocalInstanceNodes? _localNodes;
    private NodeBase[]? _localEssentialNodes;
    private NodeBase[]? _localAdvancedNodes;
    private NodeBase[]? _localPostAdvancedNodes;
    private TextButtonNode? _localAdvancedToggle;

    // Remote instance nodes
    private NativeAlltalkBuilder.RemoteInstanceNodes? _remoteNodes;
    private NodeBase[]? _remoteAllNodes;

    // EchokrauTTS instance nodes (shown in Step 1 when BackendSelection == EchokrauTTS)
    private NativeEchokrauTtsBuilder.LocalInstanceNodes? _ekLocalNodes;
    private NodeBase[]? _ekLocalAllNodes;
    private NativeEchokrauTtsBuilder.RemoteInstanceNodes? _ekRemoteNodes;
    private NodeBase[]? _ekRemoteAllNodes;

    // No instance nodes
    private TextNode? _noInstanceWarning;
    private TextInputNode? _noInstancePathInput;
    private CheckboxNode? _noInstanceGdCheck;
    private TextInputNode? _noInstanceGdLinkInput;

    private TextButtonNode? _nextButton;

    // ── Step 2: Finish ───────────────────────────────────────────────────
    private TextButtonNode? _backButton2;
    private TextNode? _finishTitle;
    private TextNode? _finishDetails;
    private TextNode? _finishHelp;
    private TextButtonNode? _finishButton;
    private CheckboxNode? _shareLinesCheck;
    private TextNode? _shareLinesHint;

    // ── Links (always visible) ───────────────────────────────────────────
    private HorizontalListNode? _linksRow;

    // Outer list reference + last-applied visibility signature. ScrollingListNode
    // doesn't auto-shrink hidden children — without an explicit RecalculateLayout()
    // every time we toggle a node's IsVisible, hidden Step-0 nodes keep their slots
    // and Step-1 content appears pushed way down. Re-flow only when the children's
    // visibility or heights changed (ListLayoutSignature).
    private ScrollingListNode? _list;
    private int? _lastVisibilitySignature;

    // Install progress bar pinned at the very top of the window. Driven by
    // IAlltalkInstanceService.CurrentInstallStatus / CurrentInstallProgress. Visible only
    // while Local install is running on Step 1; the user gets phase-level feedback
    // (Preparing → Installer → Voice samples N/M → Finalizing → Done).
    private StatusProgressBar? _installProgressBar;

    public NativeFirstTimeWindow(
        Configuration config,
        IAlltalkInstanceService alltalkInstance,
        IEchokrauTtsInstanceService echokrauTtsInstance,
        IBackendService backend,
        IFramework framework,
        IBatchModeService batchMode,
        IFirstTimeWizardController wizard)
    {
        _config = config;
        _alltalkInstance = alltalkInstance;
        _echokrauTtsInstance = echokrauTtsInstance;
        _backend = backend;
        _framework = framework;
        _batchMode = batchMode;
        _wizard = wizard;
    }

    protected override void OnFinalize(AtkUnitBase* addon) => _wizard.ReportWindowOpen(false);

    protected override void OnSetup(AtkUnitBase* addon, Span<AtkValue> atkValueSpan)
    {
        _wizard.ReportWindowOpen(true);

        var pos = ContentStartPosition;
        var size = ContentSize;
        var w = size.X;

        // Reserved progress-bar strip at the top of the window. Always present (so the
        // ScrollingListNode size below stays stable across install state changes), but the
        // bar itself is hidden until an install run kicks in.
        const float progressBarHeight = 28f;
        const float progressBarGap = 4f;
        _installProgressBar = new StatusProgressBar
        {
            Position = pos,
            Size = new Vector2(size.X, progressBarHeight),
            IsVisible = false,
        };
        _installProgressBar.ActionText = string.Empty;
        _installProgressBar.SetProgress(0f, string.Empty);
        AddNode(_installProgressBar);

        var listPos = new Vector2(pos.X, pos.Y + progressBarHeight + progressBarGap);
        var listSize = new Vector2(size.X, size.Y - progressBarHeight - progressBarGap);
        var list = new ScrollingListNode
        {
            Position = listPos,
            Size = listSize,
            FitWidth = true,
            ItemSpacing = 4,
        };
        _list = list;
        _lastVisibilitySignature = null;

        // ── Step 0: Welcome ──────────────────────────────────────────────
        _welcomeTitle = Lbl(Loc.S("Welcome to Echokraut!"), w, 14);
        _welcomeDesc = Lbl(Loc.S("Choose how you want to set up text-to-speech:"), w);
        _welcomeSep = Sep(w);

        // Engine selector (AllTalk / EchokrauTTS). Product names are not localized. These set
        // BackendSelection only — the Local/Remote/None buttons below then write the active
        // engine's InstanceType. None mode is engine-independent; the engine choice only matters
        // for Local/Remote.
        _engineLabel = Lbl(Loc.S("Choose your TTS engine:"), w);
        _engineAlltalkBtn = Btn("AllTalk", w / 2 - 4, () => _wizard.ChooseEngine(TTSBackends.Alltalk));
        _engineEkBtn = Btn("EchokrauTTS", w / 2 - 4, () => _wizard.ChooseEngine(TTSBackends.EchokrauTTS));
        _engineRow = new HorizontalListNode { Size = new Vector2(w, 26), ItemSpacing = 4 };
        _engineRow.AddNode(_engineAlltalkBtn);
        _engineRow.AddNode(_engineEkBtn);
        _engineSep = Sep(w);

        _choiceLocalBtn = Btn(Loc.S("Local TTS"), w, () => _wizard.ChooseMode(AlltalkInstanceType.Local));
        _choiceLocalDesc = Lbl(Loc.S("Runs on your GPU or CPU — best quality, requires ~20GB disk space"), w);

        _choiceRemoteBtn = Btn(Loc.S("Remote Server"), w, () => _wizard.ChooseMode(AlltalkInstanceType.Remote));
        _choiceRemoteDesc = Lbl(Loc.S("Connect to a server running your chosen TTS engine (yours or someone else's)"), w);

        _choiceNoneBtn = Btn(Loc.S("Audio Files Only"), w, () => _wizard.ChooseMode(AlltalkInstanceType.None));
        _choiceNoneDesc = Lbl(Loc.S("No generation — use pre-made audio from friends or Google Drive"), w);

        list.AddNode(_welcomeTitle);
        list.AddNode(_welcomeDesc);
        list.AddNode(_welcomeSep);
        list.AddNode(_engineLabel);
        list.AddNode(_engineRow);
        list.AddNode(_engineSep);
        list.AddNode(_choiceLocalBtn);
        list.AddNode(_choiceLocalDesc);
        list.AddNode(_choiceRemoteBtn);
        list.AddNode(_choiceRemoteDesc);
        list.AddNode(_choiceNoneBtn);
        list.AddNode(_choiceNoneDesc);

        // ── Step 1: Configure ────────────────────────────────────────────
        _backButton1 = Btn(Loc.S("Back"), 80, _wizard.Back);
        list.AddNode(_backButton1);

        // Dynamic header — title shows the chosen mode, subtitle is constant context.
        _step1Title = Lbl(string.Empty, w, 14);
        _step1Subtitle = Lbl(Loc.S("Configure your setup"), w);
        _step1Sep = Sep(w);
        list.AddNode(_step1Title);
        list.AddNode(_step1Subtitle);
        list.AddNode(_step1Sep);

        // Local instance
        _localNodes = NativeAlltalkBuilder.BuildLocalInstance(w, _config, _alltalkInstance,
            _wizard.SetInstallRoot, () => _ = _wizard.StartInstall());
        _localEssentialNodes = _localNodes.EssentialNodes;
        _localAdvancedNodes = _localNodes.AdvancedNodes;
        _localPostAdvancedNodes = _localNodes.PostAdvancedNodes;
        foreach (var n in _localEssentialNodes) list.AddNode(n);

        _localAdvancedToggle = Btn(Loc.S("[+] Advanced Options"), w, () =>
        {
            var isHidden = _localAdvancedNodes!.Length > 0 && !_localAdvancedNodes[0].IsVisible;
            foreach (var n in _localAdvancedNodes!) n.IsVisible = isHidden;
            _localAdvancedToggle!.String = isHidden ? Loc.S("[-] Advanced Options") : Loc.S("[+] Advanced Options");
            // Re-flow so the post-advanced block doesn't leave a gap when collapsed,
            // and doesn't push past the visible area when expanded.
            _list?.RecalculateLayout();
        });
        list.AddNode(_localAdvancedToggle);
        foreach (var n in _localAdvancedNodes) list.AddNode(n);
        foreach (var n in _localPostAdvancedNodes) list.AddNode(n);

        // Remote instance
        _remoteNodes = NativeAlltalkBuilder.BuildRemoteInstance(w, _config, _backend);
        _remoteAllNodes = _remoteNodes.AllNodes;
        _remoteNodes.TestConnectionButton.OnClick = () => TestConnection();
        foreach (var n in _remoteAllNodes) list.AddNode(n);

        // EchokrauTTS local + remote instance (shown when BackendSelection == EchokrauTTS)
        // Wizard: only the engines the release being installed actually contains. Nothing here can
        // unlock a newer one, so a blocked entry would be dead weight (Backend tab shows them).
        _ekLocalNodes = NativeEchokrauTtsBuilder.BuildLocalInstance(w, _config, _echokrauTtsInstance,
            _alltalkInstance.IsCudaInstalled, listUnavailableEngines: false,
            setInstallRoot: _wizard.SetInstallRoot, startInstall: () => _ = _wizard.StartInstall(),
            showLaunchFailure: false);
        _ekLocalAllNodes = _ekLocalNodes.AllNodes;
        foreach (var n in _ekLocalAllNodes) list.AddNode(n);

        _ekRemoteNodes = NativeEchokrauTtsBuilder.BuildRemoteInstance(w, _config);
        _ekRemoteAllNodes = _ekRemoteNodes.AllNodes;
        _ekRemoteNodes.TestConnectionButton.OnClick = () => TestConnection();
        foreach (var n in _ekRemoteAllNodes) list.AddNode(n);

        // No instance
        _noInstanceWarning = Lbl(Loc.S("No audio will be generated. Use pre-made audio from friends or Google Drive."), w);
        _noInstancePathInput = Inp(Loc.S("Local audio directory"), w, 260, _config.LocalSaveLocation,
            _wizard.SetLocalSaveLocation);
        _noInstanceGdCheck = Chk(Loc.S("Download from Google Drive"), w, _config.GoogleDriveDownload,
            v => { _config.GoogleDriveDownload = v; _config.Save(); });
        _noInstanceGdLinkInput = Inp(Loc.S("Google Drive share link"), w, 100, _config.GoogleDriveShareLink,
            v => { _config.GoogleDriveShareLink = v; _config.Save(); });

        list.AddNode(_noInstanceWarning);
        list.AddNode(_noInstancePathInput);
        list.AddNode(_noInstanceGdCheck);
        list.AddNode(_noInstanceGdLinkInput);

        _nextButton = Btn(Loc.S("Next"), 80, () => _wizard.Next());
        list.AddNode(_nextButton);

        // ── Step 2: Finish ───────────────────────────────────────────────
        _backButton2 = Btn(Loc.S("Back"), 80, _wizard.Back);
        _finishTitle = Lbl(Loc.S("You're all set!"), w, 14);
        // Multi-line summary node: rebuilt each frame in OnUpdate so its content
        // tracks Configuration / install state / remote test result live. Generous
        // height covers up to ~7 rows at 18px each.
        _finishDetails = new TextNode
        {
            Size = new Vector2(w, 140),
            String = string.Empty,
            FontType = FontType.Axis,
            FontSize = 12,
            TextColor = LabelColor,
        };
        _finishDetails.AddTextFlags(TextFlags.MultiLine);
        // Offered on the last page, where the user is not busy deciding anything else. Default on,
        // and said plainly rather than buried: the sentence below the box is the consent, so it names
        // what is sent and what is not instead of only praising the feature.
        _shareLinesCheck = Chk(Loc.S("Help complete the community dialogue database"), w,
            _config.ShareLinesWithCommunityDb,
            _wizard.SetShareLines);
        _shareLinesHint = Lbl(
            Loc.S("Sends the dialogue line, its language and the NPC. Never your character name."), w);

        _finishHelp = Lbl(Loc.S("Use /ek in chat to open the full configuration window."), w);
        _finishButton = Btn(Loc.S("I Understand"), 200, () => _wizard.Finish());

        list.AddNode(_backButton2);
        list.AddNode(_finishTitle);
        list.AddNode(_finishDetails);
        list.AddNode(_shareLinesCheck);
        list.AddNode(_shareLinesHint);
        list.AddNode(_finishHelp);
        list.AddNode(_finishButton);
        list.AddNode(Sep(w));

        // ── Links ────────────────────────────────────────────────────────
        _linksRow = new HorizontalListNode { Size = new Vector2(w, 26), ItemSpacing = 4 };
        var discordBtn = Btn(Loc.S("Join discord server"), 160, () => CMDHelper.OpenUrl(Constants.DISCORDURL));
        var githubBtn = Btn(Loc.S("Alltalk Github"), 120, () => CMDHelper.OpenUrl(Constants.ALLTALKGITHUBURL));
        _linksRow.AddNode(discordBtn);
        _linksRow.AddNode(githubBtn);
        list.AddNode(_linksRow);

        AddNode(list);
    }

    protected override void OnUpdate(AtkUnitBase* addon)
    {
        ScreenClampHelper.ClampToScreen(addon, Size);

        var step = _wizard.Step;
        // Engine-aware: the mode/summary/gates follow the ACTIVE engine's InstanceType, not
        // AllTalk's (BLK-1 / GAP-3). `isEk` selects which engine's Step-1 sections show.
        var isEk = _config.BackendSelection == TTSBackends.EchokrauTTS;
        var instanceType = _config.ActiveInstanceType;
        var isLocal = instanceType == AlltalkInstanceType.Local;
        var isRemote = instanceType == AlltalkInstanceType.Remote;
        var isNone = instanceType == AlltalkInstanceType.None;
        // FTU is also reachable via /ekfirst after a batch op started (e.g. user opens it
        // mid-harvest to reconfigure). Lock the choice / install / test buttons in that
        // case — same reasoning as the main config window's mode switcher.
        var batchActive = _batchMode.IsActive;

        // ── Step 0 visibility ────────────────────────────────────────────
        var s0 = step == 0;
        SetVisible(_welcomeTitle, s0);
        SetVisible(_welcomeDesc, s0);
        SetVisible(_welcomeSep, s0);
        SetVisible(_engineLabel, s0);
        SetVisible(_engineRow, s0);
        SetVisible(_engineSep, s0);
        // The SELECTED engine is the dimmed one — dimming really disables (NodeState), so marking
        // the active engine bright would disable exactly the button you switch with. Both lock
        // during a batch op.
        Dim(_engineAlltalkBtn, !batchActive && isEk);
        Dim(_engineEkBtn,      !batchActive && !isEk);
        SetVisible(_choiceLocalBtn, s0);
        SetVisible(_choiceLocalDesc, s0);
        SetVisible(_choiceRemoteBtn, s0);
        SetVisible(_choiceRemoteDesc, s0);
        SetVisible(_choiceNoneBtn, s0);
        SetVisible(_choiceNoneDesc, s0);

        // ── Step 1 visibility ────────────────────────────────────────────
        var s1 = step == 1;
        SetVisible(_backButton1, s1);
        SetVisible(_step1Title, s1);
        SetVisible(_step1Subtitle, s1);
        SetVisible(_step1Sep, s1);
        if (s1 && _step1Title != null)
        {
            _step1Title.String = isLocal ? Loc.S("Local TTS")
                : isRemote ? Loc.S("Remote Server")
                : Loc.S("Audio Files Only");
        }

        // Which engine's section shows depends on both the engine (isEk) and the mode.
        var showAtLocal  = s1 && !isEk && isLocal;
        var showAtRemote = s1 && !isEk && isRemote;
        var showEkLocal  = s1 &&  isEk && isLocal;
        var showEkRemote = s1 &&  isEk && isRemote;

        // AllTalk local nodes
        if (_localEssentialNodes != null)
            foreach (var n in _localEssentialNodes) SetVisible(n, showAtLocal);
        SetVisible(_localAdvancedToggle, showAtLocal);
        if (!showAtLocal)
        {
            if (_localAdvancedNodes != null)
                foreach (var n in _localAdvancedNodes) SetVisible(n, false);
        }
        if (_localPostAdvancedNodes != null)
            foreach (var n in _localPostAdvancedNodes) SetVisible(n, showAtLocal);
        if (showAtLocal) _localNodes?.Update(_config, _alltalkInstance, batchActive);

        // AllTalk remote nodes
        if (_remoteAllNodes != null)
            foreach (var n in _remoteAllNodes) SetVisible(n, showAtRemote);
        if (showAtRemote && _remoteNodes != null)
        {
            Dim(_remoteNodes.BaseUrlInput,         !batchActive);
            Dim(_remoteNodes.TestConnectionButton, !batchActive);
        }

        // EchokrauTTS local nodes (no advanced-options accordion — the EK builder is a flat list)
        if (_ekLocalAllNodes != null)
            foreach (var n in _ekLocalAllNodes) SetVisible(n, showEkLocal && _ekLocalNodes!.IsShownFor(n, _config));
        if (showEkLocal) _ekLocalNodes?.Update(_config, _echokrauTtsInstance, batchActive);

        // EchokrauTTS remote nodes
        if (_ekRemoteAllNodes != null)
            foreach (var n in _ekRemoteAllNodes) SetVisible(n, showEkRemote);
        if (showEkRemote && _ekRemoteNodes != null)
        {
            Dim(_ekRemoteNodes.BaseUrlInput,         !batchActive);
            Dim(_ekRemoteNodes.TestConnectionButton, !batchActive);
        }

        // No instance nodes
        SetVisible(_noInstanceWarning, s1 && isNone);
        SetVisible(_noInstancePathInput, s1 && isNone);
        SetVisible(_noInstanceGdCheck, s1 && isNone);
        SetVisible(_noInstanceGdLinkInput, s1 && isNone);
        Dim(_noInstancePathInput, !batchActive);
        Dim(_noInstanceGdCheck,   !batchActive);
        Dim(_noInstanceGdLinkInput, _config.GoogleDriveDownload && !batchActive);

        // Step-0 mode-choice buttons also lock during batch — picking a new mode mid-batch
        // would change which backend any in-flight backend call talks to.
        Dim(_choiceLocalBtn,  !batchActive);
        Dim(_choiceRemoteBtn, !batchActive);
        Dim(_choiceNoneBtn,   !batchActive);

        // Next button — gated per mode:
        //   Local : LocalInstall must be true (install completed)
        //   Remote: a successful CheckReady against the *current* BaseUrl
        //   None  : always allowed
        // Batch lock also blocks Next so the user can't advance the wizard while the
        // backend they're configuring is being touched by a running op.
        SetVisible(_nextButton, s1);
        // Gate against the ACTIVE engine's install/URL, not AllTalk's (GAP-3).
        Dim(_nextButton, _wizard.CanAdvance);

        // ── Step 2 visibility ────────────────────────────────────────────
        var s2 = step == 2;
        SetVisible(_backButton2, s2);
        SetVisible(_finishTitle, s2);
        SetVisible(_finishDetails, s2);
        SetVisible(_shareLinesCheck, s2);
        SetVisible(_shareLinesHint, s2);
        SetVisible(_finishHelp, s2);
        SetVisible(_finishButton, s2);

        if (s2 && _finishDetails != null)
            _finishDetails.String = BuildFinishSummary(instanceType, isEk);

        // Re-flow the ScrollingListNode whenever the visible block changes. Hidden nodes
        // otherwise hold their slots (game-side layout cache), so e.g. clicking "Local"
        // on Step 0 → Step 1 leaves the Local install controls floating below the now-
        // invisible Step-0 buttons. A hand-made key of step/mode/engine missed a change once
        // (E2E 20261204-222358: steps dropdown over the version line), so the children decide.
        var sig = _list == null ? (int?)null : ListLayoutSignature.Of(_list.Nodes.Select(n => (n.IsVisible, n.Height)));
        if (_lastVisibilitySignature != sig)
        {
            _lastVisibilitySignature = sig;
            _list?.RecalculateLayout();
        }

        // Install progress bar — visible while the ACTIVE engine's Local install is running OR
        // briefly showing the terminal status afterwards. The bar lives outside the scrolling
        // list (pinned to the top), so toggling its visibility doesn't perturb the list layout.
        if (_installProgressBar != null)
        {
            var installing = isEk ? _echokrauTtsInstance.Installing : _alltalkInstance.Installing;
            var installStatus = isEk ? _echokrauTtsInstance.CurrentInstallStatus : _alltalkInstance.CurrentInstallStatus;
            var installProgress = isEk ? _echokrauTtsInstance.CurrentInstallProgress : _alltalkInstance.CurrentInstallProgress;
            var hasTerminalStatus = !string.IsNullOrEmpty(installStatus);
            var showBar = s1 && isLocal && (installing || hasTerminalStatus);
            _installProgressBar.IsVisible = showBar;
            if (showBar)
            {
                _installProgressBar.ActionText = installStatus;
                _installProgressBar.SetProgress(Math.Clamp(installProgress, 0f, 1f), string.Empty);
            }
        }
    }

    /// <summary>Scrolls the wizard's list to its end / start (a view state).</summary>
    public const string ScrollEndStep = "scroll:wizard:end";
    public const string ScrollStartStep = "scroll:wizard:start";

    /// <summary>
    /// E2E stage <c>ui</c> (plan docs/plans/ingame-e2e.md › B5): Back (the button's own action), the
    /// "Test connection" button of the active engine's remote section (asks the backend, writes the result label),
    /// scrolling and the EchokrauTTS local section's dropdowns opened and closed (never a pick).
    /// Engine and mode choices change the config — the stage calls the controller for those and puts them back.
    /// </summary>
    E2eUi.E2eSweepSteps E2eUi.IE2eSweepable.SweepSteps()
    {
        var steps = new E2eUi.E2eSweepSteps()
            .Add("back", _wizard.Back)
            .Add("test-connection", TestConnection);
        var list = _list;
        if (list != null)
        {
            steps.Add(ScrollEndStep, () => list.ScrollPosition = int.MaxValue);
            steps.Add(ScrollStartStep, () => list.ScrollPosition = 0);
        }
        // Only while shown (step 1, EchokrauTTS local, its engine): opening a hidden dropdown draws its list over the page.
        if (_ekLocalNodes?.EngineDropDown is { IsVisible: true } engine) steps.DropDown("engine", engine);
        if (_ekLocalNodes?.OmniVoiceStepsDropDown is { IsVisible: true } omniVoice)
            steps.DropDown(NativeConfigWindow.OmniVoiceStepsDropDown, omniVoice);
        return steps;
    }

    private void TestConnection()
    {
        if (_wizard.RemoteTestRunning) return;

        // Route to the ACTIVE engine's remote result label; the controller tests the active backend.
        var isEk = _config.BackendSelection == TTSBackends.EchokrauTTS;
        var resultLabel = isEk ? _ekRemoteNodes?.ConnectionResultLabel : _remoteNodes?.ConnectionResultLabel;
        if (resultLabel == null) return;

        resultLabel.String = Loc.S("Testing...");
        // ContinueWith fires on a thread-pool thread; bounce to the framework thread before touching
        // ATK nodes (they must be mutated on the main game thread).
        _wizard.TestConnectionAsync().ContinueWith(t => _framework.RunOnFrameworkThread(() =>
        {
            var result = t.Result;
            resultLabel.String = result.Success
                ? Loc.S("Connection successful")
                : string.Format(Loc.S("Error: {0}"), result.Message);
        }));
    }

    /// <summary>
    /// Builds the localized multi-line summary shown on Step 2. Lines are separated
    /// by '\n'; the TextNode has TextFlags.MultiLine set in OnSetup. Engine-aware (GAP-3).
    /// </summary>
    private string BuildFinishSummary(AlltalkInstanceType instanceType, bool isEk)
    {
        var modeLabel = instanceType switch
        {
            AlltalkInstanceType.Local => Loc.S("Local TTS"),
            AlltalkInstanceType.Remote => Loc.S("Remote Server"),
            _ => Loc.S("Audio Files Only"),
        };

        var lines = new System.Collections.Generic.List<string>();
        // Engine is only meaningful for Local/Remote; None is audio-files-only (engine-independent).
        if (instanceType != AlltalkInstanceType.None)
            lines.Add($"{Loc.S("Engine")}: {(isEk ? "EchokrauTTS" : "AllTalk")}");
        lines.Add($"{Loc.S("Mode")}: {modeLabel}");

        switch (instanceType)
        {
            case AlltalkInstanceType.Local:
                lines.Add($"{Loc.S("Install path")}: {_config.TtsInstallRoot}");
                var localInstalled = isEk ? _config.EchokrauTts.LocalInstall : _config.Alltalk.LocalInstall;
                lines.Add($"{Loc.S("Install status")}: " +
                    (localInstalled ? Loc.S("Installed") : Loc.S("Not installed yet")));
                break;

            case AlltalkInstanceType.Remote:
                var baseUrl = isEk ? _config.EchokrauTts.BaseUrl : _config.Alltalk.BaseUrl;
                lines.Add($"{Loc.S("Server URL")}: {baseUrl}");
                var remoteOk = _wizard.RemoteTestSucceeded
                    && string.Equals(_wizard.RemoteTestUrlSnapshot, baseUrl, StringComparison.Ordinal);
                lines.Add($"{Loc.S("Connection")}: " +
                    (remoteOk ? Loc.S("Connection successful") : Loc.S("Not yet tested")));
                break;

            default: // None
                lines.Add($"{Loc.S("Audio path")}: {_config.LocalSaveLocation}");
                lines.Add($"{Loc.S("Google Drive")}: " +
                    (_config.GoogleDriveDownload
                        ? (string.IsNullOrWhiteSpace(_config.GoogleDriveShareLink) ? Loc.S("Enabled") : _config.GoogleDriveShareLink)
                        : Loc.S("Disabled")));
                break;
        }

        return string.Join("\n", lines);
    }



    private static TextNode Lbl(string text, float width, int fontSize = 12) => new()
    {
        Size = new Vector2(width, fontSize + 6),
        String = text,
        FontType = FontType.Axis,
        FontSize = (byte)fontSize,
    };

    private static HorizontalLineNode Sep(float width) => new()
    {
        Size = new Vector2(width, 4),
    };

    private static TextButtonNode Btn(string label, float minWidth, Action onClick)
    {
        var node = new TextButtonNode { Size = new Vector2(minWidth, 24), String = label };
        var textW = node.LabelNode.GetTextDrawSize(label).X + 36;
        if (textW > minWidth) node.Size = new Vector2(textW, 24);
        node.OnClick = onClick;
        return node;
    }

    private static CheckboxNode Chk(string label, float width, bool initial, Action<bool> onChange) => new()
    {
        Size = new Vector2(width, 24),
        String = label,
        IsChecked = initial,
        OnChecked = onChange,
    };

    private static TextInputNode Inp(string placeholder, float width, int maxChars, string initial, Action<string> onComplete)
    {
        var node = new TextInputNode
        {
            Size = new Vector2(width, 28),
            MaxCharacters = maxChars,
            PlaceholderString = placeholder,
            String = initial,
        };
        node.OnInputReceived = s => onComplete(s.ToString());
        return node;
    }
}
