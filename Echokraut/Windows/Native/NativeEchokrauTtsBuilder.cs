using System;
using System.Collections.Generic;
using System.Linq;
using Echokraut.Helper.Functional;
using System.Numerics;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Echokraut.Localization;
using Echokraut.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;
using KamiToolKit.UI.Nodes.Layout;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

/// <summary>
/// Shared builder for the EchokrauTTS instance UI sections (Backend tab + First-Time wizard),
/// parallel to <see cref="NativeAlltalkBuilder"/> but simpler: the wrapper self-bootstraps, so
/// there's no CPU-mode / Windows-11 / custom-model / install-custom-data plumbing. The install
/// path is the SHARED <c>Configuration.TtsInstallRoot</c> (same field AllTalk edits).
/// </summary>
public static class NativeEchokrauTtsBuilder
{
    /// <summary>All nodes created for the EchokrauTTS local instance section.</summary>
    public class LocalInstanceNodes
    {
        public TextInputNode InstallPathInput = null!;
        /// <summary>Red line under the path: the path problem, else why the last launch ended
        /// (<see cref="IEchokrauTtsInstanceService.LaunchFailure"/>).</summary>
        public TextNode ValidationLabel = null!;
        /// <summary>Backend tab: yes. The first-time wizard shows the install status in its own
        /// progress bar, so the reason would appear twice there.</summary>
        public bool ShowLaunchFailure = true;
        public CheckboxNode AutoStartCheck = null!;
        public CheckboxNode ResponseCacheCheck = null!;
        /// <summary>Only in the first-time wizard: what the offered engines are for. Absent (not just
        /// hidden) on the Backend tab, so it costs no layout slot there.</summary>
        public TextNode? EngineDescription;
        public TextNode EngineCaption = null!;
        public StringDropDownNode EngineDropDown = null!;
        /// <summary>Catalog entries behind <see cref="EngineDropDown"/>, label ↔ engine id + whether
        /// the installed wrapper can run it. Kept so the click handler can map a label back.</summary>
        public IReadOnlyList<TtsEngineOption> EngineOptions = [];
        // Only created + shown when a CUDA/ROCm GPU is available (fp16 is a no-op otherwise).
        public CheckboxNode? Fp16Check;
        // Qwen option — GPU-only engines, so created under the same condition as Fp16Check.
        public CheckboxNode? QwenCalmCheck;
        // Pocket TTS runs on the CPU, so its options are offered with or without a GPU.
        public TextNode PocketLayersCaption = null!;
        public StringDropDownNode PocketLayersDropDown = null!;
        public TextNode PocketStepsCaption = null!;
        public StringDropDownNode PocketStepsDropDown = null!;
        // OmniVoice runs on the GPU, but the engine dropdown already decides whether it can be picked.
        public TextNode OmniVoiceStepsCaption = null!;
        public StringDropDownNode OmniVoiceStepsDropDown = null!;
        /// <summary>Which steps value the running wrapper really uses; hidden while there is nothing to say.</summary>
        public TextNode OmniVoiceStatusLabel = null!;
        internal IReadOnlyList<PocketOption> OmniVoiceStepOptions = [];
        // The handler persists on the thread pool; until that finished, the config still holds the
        // old value and the per-frame resync must not put the old label back.
        internal Task OmniVoiceStepsPick = Task.CompletedTask;
        private readonly FrameLatch _omniVoiceStatusShown = new();
        public bool CudaAvailable;
        /// <summary>Whether the engine dropdown also lists engines the wrapper in question cannot run
        /// (Backend tab: yes, first-time wizard: no). Kept so the per-frame refresh stays consistent
        /// with how the list was first built.</summary>
        public bool ListUnavailableEngines = true;
        public TextInputNode CustomModelUrlInput = null!;
        public TextInputNode CustomVoicesUrlInput = null!;
        public TextButtonNode InstallCustomDataButton = null!;
        public HorizontalListNode InstallCustomDataRow = null!;
        public TextButtonNode InstallButton = null!;
        public TextButtonNode UpdateButton = null!;
        // Developer-only, and normally absent: see TestWrapperInstall. Lives in the install row so
        // it appears in BOTH places this section is used (Backend tab and first-time wizard) without
        // either of them knowing about it.
        public TextButtonNode TestInstallButton = null!;
        public TextNode VersionLabel = null!;
        public HorizontalListNode InstallRow = null!;
        // Width the version label may claim while the test button is hidden, and while it is shown.
        // Kept so the button costs label space only on the one machine that ever sees it.
        private float _versionLabelWidthPlain;
        private float _versionLabelWidthWithTestButton;
        private bool? _prevTestButtonShown;
        // Identity of the engine options currently rendered, so the per-frame check is a string
        // compare instead of a node rebuild.
        private string _engineSignature = string.Empty;

        /// <summary>Records the options the dropdown was built with, so the first per-frame check
        /// does not immediately rebuild what was just created.</summary>
        internal void SetEngineOptions(IReadOnlyList<TtsEngineOption> options)
        {
            EngineOptions = options;
            _engineSignature = TtsEngineAvailability.Signature(options);
        }

        internal void SetVersionLabelWidths(float plain, float withTestButton)
        {
            _versionLabelWidthPlain = plain;
            _versionLabelWidthWithTestButton = withTestButton;
        }

        internal float VersionLabelWidth(bool testButtonShown)
            => testButtonShown ? _versionLabelWidthWithTestButton : _versionLabelWidthPlain;
        // The button's visibility follows the local install, and HorizontalListNode only skips hidden
        // nodes when its layout is recalculated — so track the last state and re-flow on flip instead
        // of leaving a gap (or recalculating every frame).
        private bool? _prevUpdateButtonShown;
        public TextButtonNode StartButton = null!;
        public TextButtonNode StopButton = null!;
        public HorizontalListNode StartStopRow = null!;

        // GPU-only checkboxes (fp16, Qwen options) are included only when CUDA is available —
        // omitting them from AllNodes (rather than hiding them) keeps them from reserving empty
        // layout slots in the collapsible section.
        public NodeBase[] AllNodes =>
            [InstallPathInput, ValidationLabel, AutoStartCheck, ResponseCacheCheck, .. Described, EngineCaption, EngineDropDown, .. GpuOptions, PocketLayersCaption, PocketLayersDropDown, PocketStepsCaption, PocketStepsDropDown, OmniVoiceStepsCaption, OmniVoiceStepsDropDown, OmniVoiceStatusLabel, CustomModelUrlInput, CustomVoicesUrlInput, InstallCustomDataRow, InstallRow, StartStopRow];

        private NodeBase[] GpuOptions => CudaAvailable
            ? new NodeBase?[] { Fp16Check, QwenCalmCheck }.OfType<NodeBase>().ToArray()
            : [];

        private NodeBase[] Described => EngineDescription is null ? [] : [EngineDescription];

        /// <summary>
        /// Whether <paramref name="node"/> belongs on screen for the configured engine. Engine options
        /// (fp16 → XTTS, Qwen checkboxes → Qwen, Pocket dropdowns → Pocket) only show while their
        /// engine is selected; every other node is engine-independent. Callers AND this into their
        /// own section visibility and re-flow the list when <see cref="LayoutKey"/> changes.
        /// <para>The OmniVoice status line also needs a text: both windows ask this before
        /// <see cref="Update"/> and <see cref="LayoutKey"/> after it, so the status decided by the
        /// previous frame's <c>Update</c> is applied here, at frame start, and the key reads the same
        /// applied value; visibility and re-flow then change on the same frame.</para>
        /// </summary>
        public bool IsShownFor(NodeBase node, Configuration config)
        {
            var applies = EngineOptionScope.AppliesTo(GroupOf(node), config.EchokrauTts.TtsBackendArg);
            if (node != OmniVoiceStatusLabel) return applies;
            var statusShown = _omniVoiceStatusShown.BeginFrame();
            return applies && statusShown;
        }

        /// <summary>Changes exactly when the set of engine options on screen changes.</summary>
        public string LayoutKey(Configuration config)
        {
            var engine = config.EchokrauTts.TtsBackendArg;
            return ComposeLayoutKey(engine,
                _omniVoiceStatusShown.Applied && EngineOptionScope.AppliesTo(EngineOptionGroup.OmniVoice, engine));
        }

        internal static string ComposeLayoutKey(string engine, bool statusShown) => $"{engine}|{statusShown}";

        internal static bool StatusShown(string status) => !string.IsNullOrEmpty(status);

        private EngineOptionGroup GroupOf(NodeBase node)
        {
            if (node == Fp16Check) return EngineOptionGroup.Xtts;
            if (node == QwenCalmCheck) return EngineOptionGroup.Qwen;
            if (node == PocketLayersCaption || node == PocketLayersDropDown
                || node == PocketStepsCaption || node == PocketStepsDropDown) return EngineOptionGroup.Pocket;
            if (node == OmniVoiceStepsCaption || node == OmniVoiceStepsDropDown
                || node == OmniVoiceStatusLabel) return EngineOptionGroup.OmniVoice;
            return EngineOptionGroup.None;
        }

        public void Update(Configuration config, IEchokrauTtsInstanceService instance, bool batchActive = false)
        {
            var (pathValid, validationMsg) = NativeAlltalkBuilder.ValidateInstallPath(config.TtsInstallRoot);
            var statusLine = StatusLine(pathValid, validationMsg, ShowLaunchFailure ? instance.LaunchFailure : null);
            ValidationLabel.IsVisible = statusLine != null;
            if (statusLine != null && ValidationLabel.String != statusLine) ValidationLabel.String = statusLine;

            InstallButton.String = InstallLabel(instance, config);
            // An engine without a model for the game language would only be refused by the wrapper; the
            // dropdown label says why, and the service refuses the launch too.
            var languageBlocked = instance.ConfiguredEngineBlockedByLanguage;
            Dim(InstallButton, pathValid && !instance.Installing && !batchActive && !languageBlocked);

            UpdateVersionRow(config, instance, pathValid && !instance.Installing && !batchActive);

            UpdateTestInstallButton(instance, pathValid && !instance.Installing && !batchActive);

            // Install-custom-data only makes sense once a local install exists, and never mid-install.
            Dim(InstallCustomDataButton, pathValid && config.EchokrauTts.LocalInstall && !instance.Installing && !batchActive);

            RefreshEngineOptions(config, instance);
            UpdateOmniVoiceSteps(config, instance);

            StartButton.String = StartLabel(instance);
            // Nothing to start before an install: the wrapper lives under the install root and Start
            // only launches what is there. It used to be clickable in the first-time wizard, where
            // that is the one state guaranteed to be wrong.
            Dim(StartButton, pathValid && config.EchokrauTts.LocalInstall && !languageBlocked
                && !instance.InstanceRunning && !instance.InstanceStarting
                && !instance.Installing && !batchActive);
            Dim(StopButton, (instance.InstanceRunning || instance.InstanceStarting) && !instance.InstanceStopping);
        }

        /// <summary>
        /// Re-derives the engine dropdown when the wrapper it is judged against changed — a finished
        /// update is exactly that, and before this the freshly installed engine stayed greyed out
        /// until the plugin was reloaded (reopening the window is not enough: the nodes are created
        /// once in OnSetup and outlive it).
        /// <para>Only touched on an actual change, and never while the popup is open: assigning
        /// <c>Options</c> rebuilds the popup's button nodes, which must not happen under the user's
        /// cursor.</para>
        /// </summary>
        private void RefreshEngineOptions(Configuration config, IEchokrauTtsInstanceService instance)
        {
            if (!EngineDropDown.IsCollapsed) return;

            var options = BuildEngineOptions(config, instance, ListUnavailableEngines);
            var signature = TtsEngineAvailability.Signature(options);
            if (signature == _engineSignature) return;

            _engineSignature = signature;
            EngineOptions = options;
            EngineDropDown.Options = options.Select(o => o.Label).ToList();

            var current = TtsEngineAvailability.LabelFor(options, config.EchokrauTts.TtsBackendArg);
            EngineDropDown.SelectedOption = current;
            EngineDropDown.LabelNode.String = current;

            // The description lists exactly the engines above it, so it follows the same rebuild.
            if (EngineDescription != null)
                EngineDescription.String = TtsEngineDescriptions.Compose(options, Loc.S);
        }

        /// <summary>
        /// OmniVoice status line, plus the dropdown put back to the configured value when it changed
        /// elsewhere (E2E, the other window). Never while the popup is open or a pick is still saving.
        /// </summary>
        private void UpdateOmniVoiceSteps(Configuration config, IEchokrauTtsInstanceService instance)
        {
            var status = OmniVoiceStepsText.Status(config.EchokrauTts.OmniVoiceStepsEffective,
                instance.ActiveOmniVoiceSteps, instance.InstanceRunning, config.InstalledInstallerVersion, Loc.S);
            _omniVoiceStatusShown.Stage(StatusShown(status));
            if (OmniVoiceStatusLabel.String != status) OmniVoiceStatusLabel.String = status;

            if (!OmniVoiceStepsDropDown.IsCollapsed || !OmniVoiceStepsPick.IsCompleted) return;
            var current = PocketOptionLabels.LabelOf(OmniVoiceStepOptions, config.EchokrauTts.OmniVoiceStepsEffective);
            if (OmniVoiceStepsDropDown.SelectedOption != current) ShowOmniVoiceSteps(current);
        }

        internal void ShowOmniVoiceSteps(string label)
        {
            OmniVoiceStepsDropDown.SelectedOption = label;
            OmniVoiceStepsDropDown.LabelNode.String = label;
        }

        /// <summary>
        /// The wrapper row: one button that first offers "Check for updates" and afterwards becomes
        /// "Update" — clickable when a newer release was found, greyed out when there is none, so
        /// "you are current" stays readable instead of the button disappearing. Next to it, what is
        /// installed and what is available. Kept out of <see cref="Update"/> so that per-frame method
        /// stays within its complexity budget.
        /// </summary>
        private void UpdateVersionRow(Configuration config, IEchokrauTtsInstanceService instance, bool enabled)
        {
            var state = instance.UpdateState;
            UpdateButton.String = UpdateButtonLabel(state);
            // Only the actionable states may be clicked: "check" (costs a GitHub request) and
            // "update" (a real install). Checking and UpToDate are dead ends by design — and because
            // Dim() only lowers the alpha, the click handler enforces the very same rule.
            Dim(UpdateButton, enabled && WrapperUpdatePolicy.IsButtonActionable(state));

            // Nothing to update without a local install — the whole row is meaningless then.
            var showRow = config.EchokrauTts.LocalInstall;
            VersionLabel.IsVisible = showRow;
            VersionLabel.String = VersionLabelText(config, instance, state);

            if (_prevUpdateButtonShown != showRow)
            {
                UpdateButton.IsVisible = showRow;
                InstallRow.UpdateLayout();
                _prevUpdateButtonShown = showRow;
            }
        }

        /// <summary>
        /// Shows or hides the developer-only test-install button. Same re-flow discipline as the
        /// update button: <c>HorizontalListNode</c> only drops a hidden node from the layout when it
        /// is recalculated, so the row is re-flowed on the flip rather than every frame — and the
        /// version label is resized in the same step, since the button takes its space.
        /// </summary>
        private void UpdateTestInstallButton(IEchokrauTtsInstanceService instance, bool enabled)
        {
            var show = instance.TestInstallAvailable;
            if (_prevTestButtonShown != show)
            {
                TestInstallButton.IsVisible = show;
                VersionLabel.Width = VersionLabelWidth(show);
                InstallRow.UpdateLayout();
                _prevTestButtonShown = show;
            }
            if (!show) return;

            TestInstallButton.String = instance.Installing ? Loc.S("Test-installing...") : Loc.S("Install Test");
            Dim(TestInstallButton, enabled);
        }

        private static string UpdateButtonLabel(WrapperUpdateState state) => state switch
        {
            WrapperUpdateState.Checking => Loc.S("Checking..."),
            // A failed check goes back to offering the check, so it can simply be retried — showing
            // "Update" (disabled) there would read as "you are up to date", which we do not know.
            WrapperUpdateState.NotChecked or WrapperUpdateState.CheckFailed => Loc.S("Check for updates"),
            _ => Loc.S("Update"),
        };

        private static string VersionLabelText(Configuration config, IEchokrauTtsInstanceService instance,
                                               WrapperUpdateState state)
        {
            var installed = WrapperUpdatePolicy.Display(config.EchokrauTts.InstalledWrapperVersion);
            var wrapper = Loc.S("Wrapper");

            // Before a check, the "latest" half would only repeat the version we shipped with — that
            // is not an answer to "is there something newer", so it is left out until we know.
            return state switch
            {
                WrapperUpdateState.CheckFailed =>
                    $"{wrapper}: {installed} ({Loc.S("update check failed")}: {instance.UpdateCheckError})",
                WrapperUpdateState.UpToDate => $"{wrapper}: {installed} ({Loc.S("up to date")})",
                WrapperUpdateState.UpdateAvailable => WrapperUpdatePolicy.BuildVersionLabel(
                    config.EchokrauTts.InstalledWrapperVersion, instance.LatestWrapperVersion,
                    wrapper, Loc.S("latest")),
                _ => $"{wrapper}: {installed}",
            };
        }

        /// <summary>What the red line under the path says, null to hide it. A bad path comes first:
        /// nothing can launch until it is fixed.</summary>
        internal static string? StatusLine(bool pathValid, string validationMsg, string? launchFailure)
        {
            if (!pathValid) return validationMsg;
            return string.IsNullOrWhiteSpace(launchFailure) ? null : launchFailure;
        }

        private static string InstallLabel(IEchokrauTtsInstanceService instance, Configuration config)
        {
            if (instance.Installing) return Loc.S("Installing...");
            return config.EchokrauTts.LocalInstall ? Loc.S("Reinstall") : Loc.S("Install");
        }

        private static string StartLabel(IEchokrauTtsInstanceService instance)
        {
            if (instance.InstanceStarting) return Loc.S("Starting...");
            return instance.InstanceRunning ? Loc.S("Running") : Loc.S("Start");
        }
    }

    /// <summary>All nodes created for the EchokrauTTS remote instance section.</summary>
    public class RemoteInstanceNodes
    {
        public TextInputNode BaseUrlInput = null!;
        public TextButtonNode TestConnectionButton = null!;
        public TextNode ConnectionResultLabel = null!;

        public NodeBase[] AllNodes => [BaseUrlInput, TestConnectionButton, ConnectionResultLabel];
    }

    /// <summary>
    /// A flag decided in one frame and applied at the start of the next: <see cref="Stage"/> records it,
    /// <see cref="BeginFrame"/> makes it current, <see cref="Applied"/> reads the current value.
    /// </summary>
    internal sealed class FrameLatch
    {
        private bool _pending;

        public bool Applied { get; private set; }

        public void Stage(bool value) => _pending = value;

        public bool BeginFrame()
        {
            Applied = _pending;
            return Applied;
        }
    }

    /// <summary>
    /// The engine entries for the current state: catalog from the wrapper repo, judged against the
    /// wrapper that would run them. Shared by the initial build and the per-frame refresh so both
    /// can never answer differently.
    /// </summary>
    private static IReadOnlyList<TtsEngineOption> BuildEngineOptions(Configuration config,
        IEchokrauTtsInstanceService instance, bool listUnavailableEngines)
        => TtsEngineAvailability.ForConfig(instance.AvailableEngines, config.EchokrauTts,
            instance.LatestWrapperVersion, instance.ClientLanguageCode, listUnavailableEngines, Loc.S);

    /// <param name="listUnavailableEngines">
    /// See <see cref="TtsEngineAvailability.Build"/>: the Backend tab lists engines a newer wrapper
    /// would bring (the update button is next to them), the first-time wizard does not.
    /// </param>
    /// <param name="setInstallRoot">The wizard passes its controller's action; null = write the config directly (Backend tab).</param>
    /// <param name="startInstall">The wizard passes its controller's action; null = stop + install on the thread pool here.</param>
    public static LocalInstanceNodes BuildLocalInstance(float width, Configuration config,
        IEchokrauTtsInstanceService instance, bool cudaAvailable, bool listUnavailableEngines = true,
        Action<string>? setInstallRoot = null, Action? startInstall = null, bool showLaunchFailure = true)
    {
        var nodes = new LocalInstanceNodes
        {
            CudaAvailable = cudaAvailable,
            ListUnavailableEngines = listUnavailableEngines,
            ShowLaunchFailure = showLaunchFailure,
        };

        if (string.IsNullOrWhiteSpace(config.TtsInstallRoot))
        {
            config.TtsInstallRoot = Configuration.DefaultTtsInstallRoot;
            config.Save();
        }

        nodes.InstallPathInput = Input(Loc.S("Local install path (no spaces or dashes)"), width, 128,
            config.TtsInstallRoot,
            setInstallRoot ?? (v => { config.TtsInstallRoot = v; config.Save(); }));

        nodes.ValidationLabel = new TextNode
        {
            // Two lines: the wrapper's reasons ("… has no model for language ja (available: …). Choose
            // another engine or language.") do not fit one.
            Size = new Vector2(width, 30),
            String = Loc.S("The Alltalk path must not be empty.\r\nPlease enter a valid path."),
            FontType = FontType.Axis,
            FontSize = 12,
            TextColor = new Vector4(1f, 0.3f, 0.3f, 1f),
            IsVisible = string.IsNullOrWhiteSpace(config.TtsInstallRoot),
        };
        nodes.ValidationLabel.AddTextFlags(TextFlags.WordWrap | TextFlags.MultiLine);

        nodes.AutoStartCheck = Check(Loc.S("Auto-start local instance on plugin load"), width,
            config.EchokrauTts.AutoStartLocalInstance,
            v =>
            {
                config.EchokrauTts.AutoStartLocalInstance = v;
                config.Save();
                if (v && config.EchokrauTts.LocalInstall && !instance.InstanceRunning && !instance.InstanceStarting)
                    instance.StartInstance();
            });

        // Wrapper response cache, any engine: off makes every line a fresh generation (listening
        // tests); on leaves the wrapper's config.json in charge.
        nodes.ResponseCacheCheck = Check(Loc.S("Reuse identical lines for a few minutes (restarts local instance)"), width,
            config.EchokrauTts.ResponseCache,
            v => instance.SetResponseCache(v)); // persists + restarts if running

        // Sub-engine chosen at wrapper startup. The list comes from the wrapper repo (not from a
        // hard-coded enum), so a wrapper release can add one without a plugin release. A change
        // restarts the local instance (SwitchTtsBackend); since wrapper 0.0.2.0 that restart installs
        // the engine first if it is not there yet. Only meaningful for Local.
        nodes.EngineCaption = new TextNode
        {
            Size = new Vector2(width, 18),
            String = Loc.S("TTS engine (restarts local instance on change)"),
            FontType = FontType.Axis,
            FontSize = 12,
            TextColor = LabelColor,
        };
        // In the wizard the engine is chosen by someone seeing these names for the first time, so the
        // list is preceded by what each one is for. On the Backend tab the node is not created at all
        // — the choice has been made there, and the space is better spent on the settings.
        if (!listUnavailableEngines)
        {
            nodes.EngineDescription = new TextNode
            {
                Size = new Vector2(width, 1),
                FontType = FontType.Axis,
                FontSize = 12,
                TextColor = LabelColor,
            };
            nodes.EngineDescription.AddTextFlags(TextFlags.WordWrap | TextFlags.MultiLine);
        }

        // Engines the wrapper in question is too old for are listed but not selectable — that is how
        // the user learns an update brings a new engine. "In question" is the installed wrapper once
        // there is one, otherwise the release a fresh install would fetch. Rebuilt per frame by
        // RefreshEngineOptions when that answer changes (a wrapper update does change it).
        nodes.SetEngineOptions(BuildEngineOptions(config, instance, listUnavailableEngines));
        if (nodes.EngineDescription != null)
        {
            nodes.EngineDescription.String = TtsEngineDescriptions.Compose(nodes.EngineOptions, Loc.S);
            // Wrapped text has no height of its own: measure what it will actually occupy, or the
            // node claims one line and the rest is drawn over whatever follows.
            var measured = nodes.EngineDescription.GetTextDrawSize(false).Y;
            nodes.EngineDescription.Size = new Vector2(width, Math.Max(18f, measured + 6f));
        }
        var currentEngine = TtsEngineAvailability.LabelFor(nodes.EngineOptions, config.EchokrauTts.TtsBackendArg);
        nodes.EngineDropDown = new StringDropDownNode
        {
            Size = new Vector2(width, 24),
            Options = nodes.EngineOptions.Select(o => o.Label).ToList(),
        };
        nodes.EngineDropDown.SelectedOption = currentEngine;
        nodes.EngineDropDown.LabelNode.String = currentEngine;
        nodes.EngineDropDown.OnOptionSelected = option =>
        {
            var picked = TtsEngineAvailability.FromLabel(nodes.EngineOptions, option);
            // Unknown label, or an engine this wrapper cannot run yet: put the label back to what is
            // actually configured. A dropdown cannot grey out a single entry, so refusing the pick is
            // the guard — the "(from wrapper version X)" suffix is only the explanation.
            if (picked is not { Available: true })
            {
                var current = TtsEngineAvailability.LabelFor(nodes.EngineOptions, config.EchokrauTts.TtsBackendArg);
                nodes.EngineDropDown.SelectedOption = current;
                nodes.EngineDropDown.LabelNode.String = current;
                return;
            }

            if (string.Equals(picked.Id, config.EchokrauTts.TtsBackendArg, StringComparison.OrdinalIgnoreCase))
                return;

            nodes.EngineDropDown.SelectedOption = option;
            nodes.EngineDropDown.LabelNode.String = option;
            instance.SwitchTtsBackend(picked.Id); // persists + restarts if running
        };

        // FP16 half-precision — only meaningful for XTTS on a CUDA/ROCm GPU, so only offered when a
        // GPU is detected. Toggling restarts the local instance (precision is fixed at model load).
        if (cudaAvailable)
        {
            nodes.Fp16Check = Check(Loc.S("Faster XTTS generation with FP16 (needs NVIDIA GPU, ~1.3-1.8x)"), width,
                config.EchokrauTts.XttsFp16,
                v => instance.SetXttsFp16(v)); // persists + restarts if running
            // Qwen option (ignored by the other engines). Default is the user's choice after a
            // listening test: library temperature 0.9. (A "speaker embedding only" option existed
            // until 2026-11-15 — removed, it only ever sounded less like the voice.)
            nodes.QwenCalmCheck = Check(Loc.S("Qwen: calmer delivery (temperature 0.7 instead of 0.9)"), width,
                config.EchokrauTts.QwenTemperature <= EchokrauTtsData.CalmQwenTemperature + 0.001,
                v => instance.SetQwenTemperature(v ? EchokrauTtsData.CalmQwenTemperature : EchokrauTtsData.DefaultQwenTemperature));
        }

        // Pocket TTS: model size (24/6 layers) and decoding steps (1/4/8). Labels carry the measured
        // trade-off so the choice explains itself; the stored values are the numbers. Each size keeps
        // its own steps, and the 6-layer model has no 1 — shown with "(24 layers only)", refused.
        nodes.PocketLayersCaption = new TextNode
        {
            Size = new Vector2(width, 18),
            String = Loc.S("Pocket TTS: model size"),
            TextColor = LabelColor,
        };
        var layerOptions = PocketOptionLabels.Layers(Loc.S);
        var currentLayers = PocketOptionLabels.LabelOf(layerOptions, config.EchokrauTts.PocketLayersEffective);
        nodes.PocketLayersDropDown = new StringDropDownNode
        {
            Size = new Vector2(width, 24),
            Options = layerOptions.Select(o => o.Label).ToList(),
        };
        nodes.PocketLayersDropDown.SelectedOption = currentLayers;
        nodes.PocketLayersDropDown.LabelNode.String = currentLayers;

        nodes.PocketStepsCaption = new TextNode
        {
            Size = new Vector2(width, 18),
            String = Loc.S("Pocket TTS: decoding steps"),
            TextColor = LabelColor,
        };
        nodes.PocketStepsDropDown = new StringDropDownNode { Size = new Vector2(width, 24) };
        IReadOnlyList<PocketOption> stepOptions = [];
        void ShowSteps()
        {
            stepOptions = PocketOptionLabels.Steps(config.EchokrauTts.PocketLayersEffective, Loc.S);
            var current = PocketOptionLabels.LabelOf(stepOptions, config.EchokrauTts.PocketDecodeSteps);
            nodes.PocketStepsDropDown.Options = stepOptions.Select(o => o.Label).ToList();
            nodes.PocketStepsDropDown.SelectedOption = current;
            nodes.PocketStepsDropDown.LabelNode.String = current;
        }
        ShowSteps();

        nodes.PocketLayersDropDown.OnOptionSelected = option =>
        {
            var picked = layerOptions.FirstOrDefault(o => o.Label == option);
            if (picked == null) return;
            nodes.PocketLayersDropDown.SelectedOption = option;
            nodes.PocketLayersDropDown.LabelNode.String = option;
            instance.SetPocketLayers(picked.Value); // persists + restarts if running
            ShowSteps(); // the other size's own steps (never 1 on 6 layers)
        };
        nodes.PocketStepsDropDown.OnOptionSelected = option =>
        {
            var picked = stepOptions.FirstOrDefault(o => o.Label == option);
            if (picked is not { Allowed: true })
            {
                ShowSteps(); // put the label back to what is configured
                return;
            }
            nodes.PocketStepsDropDown.SelectedOption = option;
            nodes.PocketStepsDropDown.LabelNode.String = option;
            instance.SetPocketDecodeSteps(picked.Value); // persists + restarts if running
        };

        BuildOmniVoiceSteps(nodes, config, instance, width);

        // Custom data (already-prepared model + voice samples). The model zip lands in
        // echokrautts/models/echokraut_custom (auto-detected by the active engine), the voices zip is
        // merged into echokrautts/samples. Reuses the AllTalk model/button Loc keys; the voices hint
        // differs because EchokrauTTS uses a samples/ layout, not AllTalk's voices/ folder.
        nodes.CustomModelUrlInput = Input(Loc.S("Custom model URL (zip with one root folder)"), width, 256,
            config.EchokrauTts.CustomModelUrl,
            v => { config.EchokrauTts.CustomModelUrl = v; config.Save(); });
        nodes.CustomVoicesUrlInput = Input(Loc.S("Custom voices URL (zip of sample files)"), width, 256,
            config.EchokrauTts.CustomVoicesUrl,
            v => { config.EchokrauTts.CustomVoicesUrl = v; config.Save(); });

        // Install-only-custom-data does blocking download/extract I/O and restarts the wrapper, so run
        // it off the UI thread (same freeze-avoidance as Install/Stop). Progress surfaces via Update().
        nodes.InstallCustomDataButton = Button(Loc.S("Install only custom data"), 170, () =>
            Task.Run(() => instance.InstallCustomData(new EKEventId(0, TextSource.Backend), false)));
        nodes.InstallCustomDataRow = new HorizontalListNode { Size = new Vector2(width, 26), ItemSpacing = 4 };
        nodes.InstallCustomDataRow.AddNode(nodes.InstallCustomDataButton);

        // Stop/Install do blocking I/O (graceful-shutdown HTTP POST with a timeout + process kill),
        // so run them off the UI thread — otherwise the game freezes for up to a few seconds. The
        // UI reflects progress via the per-frame Update() reading the instance flags.
        nodes.InstallButton = Button(config.EchokrauTts.LocalInstall ? Loc.S("Reinstall") : Loc.S("Install"), 100,
            startInstall ?? (() =>
            Task.Run(() =>
            {
                if (instance.InstanceRunning || instance.InstanceStarting)
                    instance.StopInstance(new EKEventId(0, TextSource.Backend));
                instance.Install();
            })));
        var installMaxW = new[] { Loc.S("Install"), Loc.S("Reinstall"), Loc.S("Installing...") }
            .Max(s => nodes.InstallButton.LabelNode.GetTextDrawSize(s).X) + 36;
        if (installMaxW > nodes.InstallButton.Width)
            nodes.InstallButton.Size = new Vector2(installMaxW, 24);

        BuildTestInstallButton(nodes, instance);
        BuildUpdateControls(nodes, instance, width);

        nodes.InstallRow = new HorizontalListNode { Size = new Vector2(width, 26), ItemSpacing = 4 };
        nodes.InstallRow.AddNode(nodes.InstallButton);
        nodes.InstallRow.AddNode(nodes.TestInstallButton);
        nodes.InstallRow.AddNode(nodes.UpdateButton);
        nodes.InstallRow.AddNode(nodes.VersionLabel);

        // The guard is in the handler, not only in the dimming: a dimmed KamiToolKit node still
        // receives its click (same rule as the update button).
        nodes.StartButton = Button(Loc.S("Start"), 80, () =>
        {
            if (!config.EchokrauTts.LocalInstall || instance.Installing) return;
            Task.Run(() => instance.StartInstance());
        });
        var startMaxW = new[] { Loc.S("Start"), Loc.S("Starting..."), Loc.S("Running") }
            .Max(s => nodes.StartButton.LabelNode.GetTextDrawSize(s).X) + 36;
        if (startMaxW > nodes.StartButton.Width)
            nodes.StartButton.Size = new Vector2(startMaxW, 24);
        nodes.StopButton = Button(Loc.S("Stop"), 80, () => Task.Run(() => instance.StopInstance(new EKEventId(0, TextSource.Backend))));
        nodes.StartStopRow = new HorizontalListNode { Size = new Vector2(width, 26), ItemSpacing = 4 };
        nodes.StartStopRow.AddNode(nodes.StartButton);
        nodes.StartStopRow.AddNode(nodes.StopButton);

        return nodes;
    }

    /// <summary>
    /// OmniVoice diffusion steps (8/16/32) with the status line under it. A pick persists and restarts a
    /// running instance on the thread pool: the restart blocks on the wrapper's /shutdown.
    /// </summary>
    private static void BuildOmniVoiceSteps(LocalInstanceNodes nodes, Configuration config,
        IEchokrauTtsInstanceService instance, float width)
    {
        nodes.OmniVoiceStepsCaption = new TextNode
        {
            Size = new Vector2(width, 18),
            String = Loc.S(OmniVoiceStepsText.Caption),
            TextColor = LabelColor,
        };
        nodes.OmniVoiceStepOptions = OmniVoiceStepsText.Options(Loc.S);
        nodes.OmniVoiceStepsDropDown = new StringDropDownNode
        {
            Size = new Vector2(width, 24),
            Options = nodes.OmniVoiceStepOptions.Select(o => o.Label).ToList(),
        };
        nodes.ShowOmniVoiceSteps(
            PocketOptionLabels.LabelOf(nodes.OmniVoiceStepOptions, config.EchokrauTts.OmniVoiceStepsEffective));
        nodes.OmniVoiceStepsDropDown.OnOptionSelected = option =>
        {
            var picked = nodes.OmniVoiceStepOptions.FirstOrDefault(o => o.Label == option);
            // A restart in the middle of a start/stop would race it; the pick is refused instead.
            if (picked is not { Allowed: true } || instance.InstanceStarting || instance.InstanceStopping)
            {
                nodes.ShowOmniVoiceSteps(PocketOptionLabels.LabelOf(nodes.OmniVoiceStepOptions,
                    config.EchokrauTts.OmniVoiceStepsEffective));
                return;
            }
            nodes.ShowOmniVoiceSteps(option);
            nodes.OmniVoiceStepsPick = Task.Run(() => instance.SetOmniVoiceSteps(picked.Value));
        };

        // Two lines: the mismatch text does not fit one.
        nodes.OmniVoiceStatusLabel = new TextNode
        {
            Size = new Vector2(width, 30),
            String = string.Empty,
            FontType = FontType.Axis,
            FontSize = 12,
            TextColor = LabelColor,
        };
        nodes.OmniVoiceStatusLabel.AddTextFlags(TextFlags.WordWrap | TextFlags.MultiLine);
    }

    /// <summary>
    /// Developer-only "Install Test" button: installs the wrapper from a locally built zip instead of
    /// a published release. Starts hidden and is shown per frame only while
    /// <see cref="IEchokrauTtsInstanceService.TestInstallAvailable"/> holds, so on every other
    /// machine this is an invisible, never-flowed node.
    /// </summary>
    private static void BuildTestInstallButton(LocalInstanceNodes nodes, IEchokrauTtsInstanceService instance)
    {
        // Same off-thread treatment as Install: this stops the instance, unpacks a zip and kicks off
        // the bootstrap, all of it blocking.
        nodes.TestInstallButton = Button(Loc.S("Install Test"), 120, () =>
            Task.Run(() =>
            {
                // Dim() only lowers alpha — ATK still delivers the click, so the dead states are
                // rejected here as well.
                if (instance.Installing || !instance.TestInstallAvailable) return;
                if (instance.InstanceRunning || instance.InstanceStarting)
                    instance.StopInstance(new EKEventId(0, TextSource.Backend));
                instance.InstallTestWrapper();
            }));
        nodes.TestInstallButton.IsVisible = false;
        var maxW = new[] { Loc.S("Install Test"), Loc.S("Test-installing...") }
            .Max(str => nodes.TestInstallButton.LabelNode.GetTextDrawSize(str).X) + 36;
        if (maxW > nodes.TestInstallButton.Width)
            nodes.TestInstallButton.Size = new Vector2(maxW, 24);
    }

    /// <summary>
    /// Wrapper-update button + version label, both living in the install row. The button starts
    /// hidden — <see cref="LocalInstanceNodes.Update"/> decides per frame whether an update is
    /// actually available and re-flows the row when that flips.
    /// </summary>
    private static void BuildUpdateControls(LocalInstanceNodes nodes, IEchokrauTtsInstanceService instance, float width)
    {
        // One button, two jobs — see UpdateVersionRow. Both run off the UI thread: the check does a
        // network round-trip, the update does the same blocking stop/download/install work Install
        // does. The installer keeps samples/ + models/, so voices and models are never re-downloaded.
        nodes.UpdateButton = Button(Loc.S("Check for updates"), 90, () =>
        {
            // The greyed-out look does NOT block the click — Dim() only lowers the node's alpha and
            // ATK still delivers the event. So the dead states are rejected here, not by appearance.
            var state = instance.UpdateState;
            if (instance.Installing || !WrapperUpdatePolicy.IsButtonActionable(state)) return;
            Task.Run(async () =>
            {
                if (state != WrapperUpdateState.UpdateAvailable)
                {
                    await instance.CheckForWrapperUpdateAsync();
                    return;
                }
                if (instance.InstanceRunning || instance.InstanceStarting)
                    instance.StopInstance(new EKEventId(0, TextSource.Backend));
                instance.UpdateWrapper();
            });
        });
        nodes.UpdateButton.IsVisible = false;
        // Sized to the longest label it can ever show, so it doesn't jump between states.
        var updateMaxW = new[] { Loc.S("Update"), Loc.S("Check for updates"), Loc.S("Checking...") }
            .Max(s => nodes.UpdateButton.LabelNode.GetTextDrawSize(s).X) + 36;
        if (updateMaxW > nodes.UpdateButton.Width)
            nodes.UpdateButton.Size = new Vector2(updateMaxW, 24);

        // Whatever the buttons don't claim, down to a floor that keeps the label readable. Two
        // widths, because the test button is hidden on every machine but the developer's: charging
        // its width to the label unconditionally would shorten the version text for everyone.
        nodes.SetVersionLabelWidths(
            Math.Max(80f, width - nodes.InstallButton.Width - nodes.UpdateButton.Width - 12),
            Math.Max(80f, width - nodes.InstallButton.Width - nodes.UpdateButton.Width
                          - nodes.TestInstallButton.Width - 16));
        nodes.VersionLabel = Label(string.Empty, nodes.VersionLabelWidth(false));
        nodes.VersionLabel.Size = new Vector2(nodes.VersionLabelWidth(false), 24);
        nodes.VersionLabel.AddTextFlags(TextFlags.Ellipsis);
    }

    public static RemoteInstanceNodes BuildRemoteInstance(float width, Configuration config)
    {
        var nodes = new RemoteInstanceNodes();

        nodes.BaseUrlInput = Input(Loc.S("EchokrauTTS base URL"), width, 80, config.EchokrauTts.BaseUrl,
            v => { config.EchokrauTts.BaseUrl = v; config.Save(); });

        nodes.TestConnectionButton = Button(Loc.S("Test"), 60, () => { });
        nodes.ConnectionResultLabel = new TextNode
        {
            Size = new Vector2(width, 20),
            String = " ",
            FontType = FontType.Axis,
            FontSize = 12,
            TextColor = LabelColor,
        };

        return nodes;
    }

}
