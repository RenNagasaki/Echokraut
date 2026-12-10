using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Echokraut.DataClasses;
using Echokraut.DataClasses.Database;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Echokraut.Localization;
using Echokraut.Services;
using Echotools.UI;
using Echotools.UI.Nodes;
using Echotools.Logging.Enums;
using Echotools.Logging.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit;
using KamiToolKit.Core.Enums;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;
using KamiToolKit.UI.Nodes.Layout;
using Lumina.Text.ReadOnly;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

public sealed unsafe class NativeVoiceClipManagerWindow : NativeAddon, E2eUi.IE2eSweepable
{
    private readonly IDatabaseService _db;
    private readonly IVoiceClipManagerService _voiceClipManager;
    private readonly IAudioPlaybackService _audioPlayback;
    private readonly INpcDataService _npcData;
    private readonly IGameObjectService _gameObjects;
    private readonly IClientState _clientState;
    private readonly ILogService _log;
    private readonly IBackendService _backend;
    private readonly Action _toggleConfig;
    private readonly Action _toggleGameDataTools;

    // Generation status bar (harvest progress + start/stop now lives in NativeGameDataToolsWindow)
    private StatusProgressBar? _statusBar;
    private TextNode? _backendStatusLabel;
    private DynamicIconButtonNode? _settingsButton;
    private DynamicIconButtonNode? _gameDataToolsButton;
    private TextButtonNode? _genAllToggleButton;
    private CancellationTokenSource? _genAllCts;
    private bool _genAllRunning;
    private int _genAllDone;
    // Written from the generation continuation, shown by the status-bar update.
    private volatile string? _genAllResultText;
    private int _genAllTotal;
    private int _statusUpdateCounter;
    private bool _statusForceRecompute;
    private volatile bool _statusCalcRunning;
    private volatile int _statusTotalClips;
    private volatile int _statusTotalSaved;

    // Layout
    private float _contentWidth;

    // Filter
    private TextInputNode? _filterInput;
    private string _filterText = "";

    // Quest type filter
    private StringDropDownNode? _questTypeDropDown;
    private int _selectedQuestType = -1; // -1 = All
    private int _pendingQuestTypeSelection = -1;
    private string[]? _questTypeLabels;
    // Maps dropdown index → QuestType enum value (-1 = all, 0-6 = enum values)
    private static readonly int[] QuestTypeValues = { -1, 1, 2, 3, 4, 5, 6, 0 };

    // Tabs
    private TabBarNode? _tabBar;
    private int _activeTab;
    // Virtualized tree (KTK TreeListNode) — headers = NPCs, rows = quest-type groups. The node
    // pools a fixed set of row views and only updates content/visibility/position, so there is no
    // per-item dispose/rebuild cycle (this replaced the old ScrollingTreeNode/TreeListCategoryNode
    // build-and-destroy model that fed the ATK draw-node-list crash class).
    private TreeListNode<VcRow, VoiceClipRowNode>?[] _treePanels = new TreeListNode<VcRow, VoiceClipRowNode>?[2];
    private readonly TreeScrollView[] _scrollViews;
    private Vector2 _treePos;
    private Vector2 _treeSize;
    // TreeListNode.OnScrollUpdate returns before its own collision refresh and the tree root has no
    // HasCollision, so the window refreshes the addon's collision list after every Options/scroll/tab change.
    private bool _collisionListStale;

    // Build: inputs are snapshotted on the framework thread, the DB work runs in Task.Run, and only the
    // newest result is applied in OnUpdate with one Options assignment.
    private readonly TimeProvider _time;
    private readonly object _resultLock = new();
    private BuildResult? _pendingResult;
    private CancellationTokenSource? _buildCts;
    private int _buildNumber;
    private bool _inFlightToTop;
    private bool _buildToTopRequested;
    private DateTimeOffset? _searchPendingSince;
    private DateTimeOffset? _refreshPendingSince;
    // Set from event/continuation threads, turned into _refreshPendingSince on the framework thread.
    private volatile bool _refreshRequested;
    private int _lastNpcCount;
    private int _lastPlayerCount;
    private bool _firstFrame = true; // skip first OnUpdate to let OnSetup settle

    // Detail window reference
    private NativeVoiceClipDetailWindow? _detailWindow;

    // NPC edit popup reference (Race/Gender override)
    private NativeNpcEditWindow? _npcEditWindow;

    /// <summary>
    /// The character-edit popup, exposed so <c>NativeWindowManager</c> can include it in the
    /// click hit-test that keeps NPC dialogue from advancing (see <c>WindowHitTest</c>).
    /// It is created on demand, so the manager cannot hold a reference of its own.
    /// </summary>
    internal KamiToolKit.Core.Primitives.NativeAddon.NativeAddon? NpcEditWindow => _npcEditWindow;

    private readonly Configuration _config;

    // Game-Data-Tools icon button "enabled" snapshot — gates NodeFlags toggles on
    // transitions only (CLAUDE.md: AddNodeFlags every frame can crash the game).
    private bool? _gameDataBtnEnabledState;

    public NativeVoiceClipManagerWindow(
        IDatabaseService db,
        IVoiceClipManagerService voiceClipManager,
        IAudioPlaybackService audioPlayback,
        INpcDataService npcData,
        IGameObjectService gameObjects,
        IClientState clientState,
        ILogService log,
        IBackendService backend,
        Configuration config,
        Action toggleConfig,
        Action toggleGameDataTools,
        IGameVoiceCharacterService gameVoiceCharacters,
        IGameVoiceCharacterLookup gameVoiceLookup,
        Action<string> openGameVoiceCharacter,
        Action<string> showGameVoiceCharacters,
        TimeProvider? timeProvider = null)
    {
        _db = db;
        _voiceClipManager = voiceClipManager;
        _audioPlayback = audioPlayback;
        _npcData = npcData;
        _gameObjects = gameObjects;
        _clientState = clientState;
        _log = log;
        _backend = backend;
        _config = config;
        _toggleConfig = toggleConfig;
        _toggleGameDataTools = toggleGameDataTools;
        _gameVoiceCharacters = gameVoiceCharacters;
        _gameVoiceLookup = gameVoiceLookup;
        _openGameVoiceCharacter = openGameVoiceCharacter;
        _showGameVoiceCharacters = showGameVoiceCharacters;
        _time = timeProvider ?? TimeProvider.System;
        _scrollViews = new[] { new TreeScrollView(this, 0), new TreeScrollView(this, 1) };

        // Subscribed for the window's lifetime: OnFinalize runs on every close, an unsubscribe there
        // dropped every refresh after the first close.
        _onVoiceClipUpdated = () => _refreshRequested = true;
        _onVoiceClipLogged = () => _refreshRequested = true;
        _voiceClipManager.VoiceClipUpdated += _onVoiceClipUpdated;
        _db.VoiceClipLogged += _onVoiceClipLogged;
    }

    private readonly Action _onVoiceClipUpdated;
    private readonly Action _onVoiceClipLogged;
    // Handed to "Edit Character" for its game-voice line and button.
    private readonly IGameVoiceCharacterService _gameVoiceCharacters;
    private readonly IGameVoiceCharacterLookup _gameVoiceLookup;
    private readonly Action<string> _openGameVoiceCharacter;
    private readonly Action<string> _showGameVoiceCharacters;

    protected override void OnFinalize(AtkUnitBase* addon)
    {
        CancelBuild();
    }

    public void SetDetailWindow(NativeVoiceClipDetailWindow detailWindow)
    {
        _detailWindow = detailWindow;
    }

    protected override void OnSetup(AtkUnitBase* addon, Span<AtkValue> atkValueSpan)
    {
        // The window object outlives a close, its trees do not: build them again.
        CancelBuild();
        _searchPendingSince = null;
        _refreshPendingSince = null;
        // The search field and quest-type dropdown are created empty / on "All": filter like they show.
        _filterText = "";
        _selectedQuestType = -1;
        _pendingQuestTypeSelection = -1;
        _statusForceRecompute = true;
        _firstFrame = true;
        var pos = ContentStartPosition;
        var size = ContentSize;
        _contentWidth = size.X;
        const float topRowH = 28f;

        // Quest-type filter (NPC tree pre-filter). Harvest controls now live exclusively in
        // the Game Data Tools window — the dropdown sits at the left edge where the harvest
        // button used to be.
        _questTypeLabels = new[]
        {
            Loc.S("All"), Loc.S("Main Scenario"), Loc.S("Side Quest"),
            Loc.S("Unlock / Class Quest"), Loc.S("Beast Tribe"),
            Loc.S("Repeatable"), Loc.S("Seasonal Event"), Loc.S("Non-Quest Dialog")
        };
        _questTypeDropDown = new StringDropDownNode
        {
            Size = new Vector2(180, topRowH),
            Position = pos,
            MaxListOptions = 8,
            Options = new List<string>(_questTypeLabels),
        };
        _questTypeDropDown.SelectedOption = _questTypeLabels[0];
        _questTypeDropDown.LabelNode.String = _questTypeLabels[0];
        _questTypeDropDown.OnOptionSelected = selected => _pendingQuestTypeSelection = Array.IndexOf(_questTypeLabels, selected);
        AddNode(_questTypeDropDown);

        var tabY = pos.Y + topRowH + 4;
        const float tabH = 32f;

        _tabBar = new TabBarNode { Size = new Vector2(size.X, tabH), Position = new Vector2(pos.X, tabY) };
        _tabBar.AddTab(Loc.S("NPCs"), () => ShowPanel(0));
        _tabBar.AddTab(Loc.S("Players"), () => ShowPanel(1));
        AddNode(_tabBar);

        // Generate all row + progress bar
        const float genRowH = 28f;
        var genRowY = tabY + tabH + 2;
        var genMeasure = new TextButtonNode { Size = new Vector2(100, genRowH), String = Loc.S("Generate All Unsaved") };
        var genW1 = genMeasure.LabelNode.GetTextDrawSize(Loc.S("Generate All Unsaved")).X + 36;
        var genW2 = genMeasure.LabelNode.GetTextDrawSize(Loc.S("Stop")).X + 36;
        var genBtnW = Math.Max(genW1, genW2);
        genMeasure.Dispose();

        _genAllToggleButton = new TextButtonNode
        {
            Size = new Vector2(genBtnW, genRowH),
            Position = new Vector2(pos.X, genRowY),
            String = Loc.S("Generate All Unsaved"),
        };
        _genAllToggleButton.OnClick = () =>
        {
            if (_genAllRunning)
            {
                _genAllCts?.Cancel();
                return;
            }

            _genAllRunning = true;
            _genAllCts?.Dispose();
            _genAllCts = new CancellationTokenSource();
            if (_genAllToggleButton != null) _genAllToggleButton.String = Loc.S("Stop");
            _genAllResultText = null;

            // Gather ALL clips matching current language + quest type filter for active tab
            var allClips = new List<VoiceClipEntity>();
            var langInt = (int)_clientState.ClientLanguage;
            var chars = _activeTab == 0 ? _db.GetNpcs() : _db.GetPlayers();
            foreach (var c in chars)
            {
                if (c.Language != langInt) continue;
                var clips = _db.GetVoiceClipsForCharacter(c.Id, 100000);
                if (_selectedQuestType >= 0)
                    clips = clips.FindAll(vc => vc.QuestType == _selectedQuestType);
                allClips.AddRange(clips);
            }

            _voiceClipManager.GenerateAllUnsaved(allClips, (done, total) =>
            {
                _genAllDone = done;
                _genAllTotal = total;
            }, _genAllCts.Token).ContinueWith(t =>
            {
                _genAllResultText = t.IsCompletedSuccessfully ? VoiceClipGenerationText.Summary(t.Result) : null;
                _genAllRunning = false;
                _genAllDone = 0;
                _genAllTotal = 0;
                if (_genAllToggleButton != null) _genAllToggleButton.String = Loc.S("Generate All Unsaved");
                _refreshRequested = true;
            });
        };
        AddNode(_genAllToggleButton);

        _statusBar = new StatusProgressBar
        {
            Position = new Vector2(pos.X + genBtnW + 4, genRowY),
            Size = new Vector2(size.X - genBtnW - 4, genRowH),
        };
        AddNode(_statusBar);

        // Filter input
        const float filterH = 28f;
        var filterY = genRowY + genRowH + 2;
        _filterInput = new TextInputNode
        {
            Size = new Vector2(size.X, filterH),
            Position = new Vector2(pos.X, filterY),
            MaxCharacters = 80,
            PlaceholderString = Loc.S("Search..."),
            String = "",
        };
        _filterInput.OnInputReceived = s =>
        {
            _filterText = s.ToString();
            _searchPendingSince = _time.GetUtcNow();
        };
        AddNode(_filterInput);

        const float bottomRowH = 28f;
        const float settingsBtnSize = 28f;
        const float settingsBtnGap = 4f;
        var treeTop = filterY + filterH + 2;
        _treePos = new Vector2(pos.X, treeTop);
        _treeSize = new Vector2(size.X, pos.Y + size.Y - treeTop - bottomRowH - 4);
        var pagY = pos.Y + size.Y - bottomRowH;

        // Settings (gear) button — same DynamicIconButtonNode pattern as DialogTalkController.
        // Sits at the very bottom-left, opens the config window on click.
        _settingsButton = new DynamicIconButtonNode
        {
            Position = new Vector2(pos.X, pagY),
            Size = new Vector2(settingsBtnSize, settingsBtnSize),
            Icon = CircleButtonIcon.GearCog,
            Tooltip = Loc.S("Open configuration window"),
            OnClick = () => _toggleConfig(),
        };
        // Manual hover highlight + tooltip — in NativeAddon contexts only ImageNode events
        // fire reliably (same reason DynamicIconButtonNode reroutes OnClick to ImageNode).
        // The Tooltip setter registers MouseOver/MouseOut on the button itself, which never
        // fires here, so we drive ShowTooltip/HideTooltip manually from the ImageNode events
        // we know work.
        WireIconButtonHover(_settingsButton, () => _settingsButton != null,
            _settingsButton.ShowTooltip, _settingsButton.HideTooltip);
        AddNode(_settingsButton);

        // Game Data Tools button — opens the bulk-data window (harvest + voice pack).
        // Same DynamicIconButtonNode pattern as the settings button; sits one slot to its right.
        // Icon UV (168, 84) on Character.tex matches CircleButtonIcon.GearCogWithChatBubble — a gear
        // wedded to a speech bubble, fitting for "data + dialog tooling".
        _gameDataToolsButton = new DynamicIconButtonNode
        {
            Position = new Vector2(pos.X + settingsBtnSize + settingsBtnGap, pagY),
            Size = new Vector2(settingsBtnSize, settingsBtnSize),
            Icon = CircleButtonIcon.GearCogWithChatBubble,
            Tooltip = Loc.S("Open Game Data Tools window"),
            OnClick = () => _toggleGameDataTools(),
        };
        // Both MouseOver and MouseOut bail when disabled so the None-mode dimmed look is
        // owned exclusively by ATK's disabled timeline; without the MouseOut gate, the
        // cursor leaving a dimmed button reset MultiplyColor to (1,1,1) and the icon
        // snapped brighter than its disabled state.
        WireIconButtonHover(_gameDataToolsButton,
            () => _gameDataToolsButton != null && _gameDataToolsButton.IsEnabled,
            _gameDataToolsButton.ShowTooltip, _gameDataToolsButton.HideTooltip);
        AddNode(_gameDataToolsButton);

        // Backend reachability indicator — to the right of both icon buttons, on the bottom row.
        var backendStatusX = 2 * (settingsBtnSize + settingsBtnGap);
        _backendStatusLabel = new TextNode
        {
            Position = new Vector2(pos.X + backendStatusX, pagY + 5),
            Size = new Vector2(size.X - backendStatusX, bottomRowH - 10),
            String = "",
            FontType = FontType.Axis,
            FontSize = 12,
            AlignmentType = AlignmentType.Left,
            TextColor = LabelColor,
        };
        AddNode(_backendStatusLabel);

        for (var i = 0; i < 2; i++)
        {
            var tree = new TreeListNode<VcRow, VoiceClipRowNode>
            {
                Position = _treePos,
                Size = _treeSize,
                ItemSpacing = VcmTreeView.ItemSpacing,
                NoResultsString = Loc.S("No voice clips found."),
            };
            // Clicking a quest-type row opens the detail window with that group's clips. Per-NPC
            // actions (Generate All / Delete All / Edit Character) now live in the detail window.
            tree.OnOptionSelected = row =>
            {
                if (row == null) return;
                var mapData = _npcData.MappedNpcs.FirstOrDefault(n => n.ToString() == row.NpcKey)
                           ?? _npcData.MappedPlayers.FirstOrDefault(n => n.ToString() == row.NpcKey);
                _detailWindow?.ShowVoiceClips(row.DetailTitle, row.VoiceClips, row.NpcKey,
                    mapData != null ? () => OpenNpcEdit(mapData) : null);
            };
            _treePanels[i] = tree;
            AddNode(tree);
        }

        ShowPanel(0);
    }

    protected override void OnUpdate(AtkUnitBase* addon)
    {
        ScreenClampHelper.ClampToScreen(addon, Size);

        if (_collisionListStale)
        {
            _collisionListStale = false;
            addon->UpdateCollisionNodeList(false);
        }

        // Skip first frame so OnSetup node creation doesn't compound with data loading
        if (_firstFrame) { _firstFrame = false; return; }

        var liveGen = _config.HasLiveGeneration;
        UpdateGenAllButtonState(liveGen);

        // Game Data Tools icon button: ApplyEnabled routes through ATK's component-disabled state
        // (SetEnabledState triggers the FFXIV-standard disabled timeline — alpha ~0.7, multiplier
        // 0.5 — and silences cursor flip + click anim) AND strips the ImageNode's mouse flags, which
        // is where this button's click actually arrives. The hover handlers wired on ImageNode bail
        // on IsEnabled (see OnSetup); the disable transition itself force-clears any stuck hover
        // state so the dimmed button never lingers brightened or showing a tooltip.
        if (_gameDataToolsButton != null && _gameDataBtnEnabledState != liveGen)
        {
            _gameDataBtnEnabledState = liveGen;
            _gameDataToolsButton.ApplyEnabled(liveGen);
            if (!liveGen)
            {
                _gameDataToolsButton.ImageNode.MultiplyColor = new System.Numerics.Vector3(1f, 1f, 1f);
                _gameDataToolsButton.HideTooltip();
            }
        }

        // Process deferred quest type selection
        if (_pendingQuestTypeSelection >= 0)
        {
            _selectedQuestType = QuestTypeValues[_pendingQuestTypeSelection];
            _pendingQuestTypeSelection = -1;
            _buildToTopRequested = true;
            // Force the status bar to recompute against the new filter on the next frame
            _statusForceRecompute = true;
        }

        // Update status bar
        UpdateStatusBar();

        ScheduleBuilds(_time.GetUtcNow());
        ApplyBuildResult();
    }

    /// <summary>
    /// Filter, search, quest type and tab change build at once (search after its trailing-edge debounce) and go to
    /// the top; clip events and mapped-count changes are coalesced and keep the first visible NPC.
    /// </summary>
    private void ScheduleBuilds(DateTimeOffset now)
    {
        if (_npcData.MappedNpcs.Count != _lastNpcCount || _npcData.MappedPlayers.Count != _lastPlayerCount)
            _refreshPendingSince ??= now;
        if (_refreshRequested)
        {
            _refreshRequested = false;
            _refreshPendingSince ??= now;
        }

        if (VcmTreeView.IsDue(_searchPendingSince, now, VcmTreeView.SearchDelay))
        {
            _searchPendingSince = null;
            _buildToTopRequested = true;
        }

        if (_buildToTopRequested)
        {
            _buildToTopRequested = false;
            _refreshPendingSince = null;
            StartBuild(keepPosition: false);
        }
        else if (VcmTreeView.IsDue(_refreshPendingSince, now, VcmTreeView.RefreshDelay))
        {
            _refreshPendingSince = null;
            StartBuild(keepPosition: true);
        }
    }

    /// <summary>
    /// E2E stage <c>ui</c> (plan docs/plans/ingame-e2e.md › B5): both tabs, the quest-type dropdown opened and
    /// closed (the pick is a control for the controls part: a view filter), both trees as List controls, and the first row of the NPC tree clicked (opens the detail view, changes nothing).
    /// </summary>
    E2eUi.E2eSweepSteps E2eUi.IE2eSweepable.SweepSteps()
    {
        var steps = new E2eUi.E2eSweepSteps()
            .Add("tab:npcs", () => SelectTab(0, Loc.S("NPCs")))
            .DropDown("quest-type", _questTypeDropDown)
            .Pick("quest-type", _questTypeDropDown)
            .Type("search", _filterInput)
            .Command(OwnedWindowActions.EditCharacterPrefix, name =>
            {
                if (_npcData.MappedNpcs.FirstOrDefault(n => n.Name == name && n.Language == _clientState.ClientLanguage) is { } npc)
                    OpenNpcEdit(npc);
            })
            .List("npcs", _scrollViews[0]);
        var firstRow = _treePanels[0]?.Options.Values.SelectMany(rows => rows).FirstOrDefault();
        if (firstRow != null)
            steps.Add("tree:open-first-row", () =>
            {
                SelectTab(0, Loc.S("NPCs"));
                _treePanels[0]?.OnOptionSelected?.Invoke(firstRow);
            });
        return steps
            .Add("tab:players", () => SelectTab(1, Loc.S("Players")))
            .List("players", _scrollViews[1])
            .Add("tab:npcs:again", () => SelectTab(0, Loc.S("NPCs")));
    }

    private void SelectTab(int index, string label)
    {
        _tabBar?.SelectTab(label);
        ShowPanel(index);
    }

    private void ShowPanel(int index)
    {
        _activeTab = index;
        for (var i = 0; i < 2; i++)
            SetVisible(_treePanels[i], i == index);
        _collisionListStale = true;
        _buildToTopRequested = true;
    }

    private sealed record BuildLabels(IReadOnlyDictionary<int, string> QuestTypes, string Chat, string VoiceClips, string Generated);

    private sealed record BuildInput(
        int Number, int Tab, bool KeepPosition, List<NpcMapData> Characters, int QuestType, BuildLabels Labels);

    private sealed record BuildResult(int Number, int Tab, bool KeepPosition, Dictionary<ReadOnlySeString, List<VcRow>> Options);

    // Loc.S reads the language override the E2E `lang` part switches, so labels are read here, never in the build.
    private static BuildLabels CaptureLabels() => new(
        Enum.GetValues<QuestType>().ToDictionary(qt => (int)qt, qt => GetQuestTypeLabel((int)qt)),
        Loc.S("Chat"), Loc.S("Voice Clips"), Loc.S("Generated"));

    private void StartBuild(bool keepPosition)
    {
        _buildCts?.Cancel();
        var cts = new CancellationTokenSource();
        _buildCts = cts;
        var number = ++_buildNumber;

        // A superseded build that went to the top hands that on, else a refresh would keep a stale position.
        keepPosition = keepPosition && !_inFlightToTop;
        _inFlightToTop = !keepPosition;

        _lastNpcCount = _npcData.MappedNpcs.Count;
        _lastPlayerCount = _npcData.MappedPlayers.Count;
        var tab = _activeTab;
        var source = tab == 0 ? _npcData.MappedNpcs : _npcData.MappedPlayers;
        var input = new BuildInput(number, tab, keepPosition,
            VcmTreeView.Filter(source, _clientState.ClientLanguage, _filterText),
            _selectedQuestType, CaptureLabels());

        System.Threading.Tasks.Task.Run(() => RunBuild(input, cts.Token));
    }

    private void CancelBuild()
    {
        _buildCts?.Cancel();
        _buildCts = null;
        _buildNumber++;
        _inFlightToTop = false;
        lock (_resultLock) _pendingResult = null;
    }

    /// <summary>
    /// Worker thread: touches only the build input, the services and <see cref="_pendingResult"/>.
    /// Every mapped NPC shows as a header, also without clips (unspoken-to NPCs and migrated configs).
    /// </summary>
    private void RunBuild(BuildInput input, CancellationToken token)
    {
        try
        {
            var characters = input.Characters;
            if (input.QuestType >= 0)
                characters = FilterByQuestType(characters, input.QuestType);

            var options = new Dictionary<ReadOnlySeString, List<VcRow>>();
            foreach (var mapData in characters)
            {
                if (token.IsCancellationRequested) return;
                ReadOnlySeString header = $"{mapData.Name}  |  {mapData.Gender}  |  {mapData.Race}";
                options[header] = BuildRowsForNpc(mapData, input);
            }

            if (token.IsCancellationRequested) return;
            var result = new BuildResult(input.Number, input.Tab, input.KeepPosition, options);
            lock (_resultLock)
            {
                if (_pendingResult == null || _pendingResult.Number < result.Number)
                    _pendingResult = result;
            }
        }
        catch (Exception ex)
        {
            _log.Error(nameof(RunBuild), $"Voice clip tree build failed: {ex}", new EKEventId(0, TextSource.None));
        }
    }

    private List<NpcMapData> FilterByQuestType(List<NpcMapData> characters, int questType)
    {
        var charIds = _db.GetCharacterIdsWithQuestType(questType);
        var keys = new HashSet<string>();
        // GetNpcs/GetPlayers hand out the service's cached lists: copy before enumerating off the frame thread.
        foreach (var c in _db.GetNpcs().ToList().Concat(_db.GetPlayers().ToList()))
            if (charIds.Contains(c.Id))
                keys.Add($"{c.Name}|{c.Gender}|{c.Race}|{c.Language}");
        return characters.FindAll(n => keys.Contains($"{n.Name}|{(int)n.Gender}|{(int)n.Race}|{(int)n.Language}"));
    }

    /// <summary>
    /// Builds the quest-type group rows for one NPC (MSQ first, then by type). Each row carries the
    /// group's clips so the detail window can open without re-querying. Returns an empty list for
    /// NPCs with no resolved character or no clips (the header still shows).
    /// </summary>
    private List<VcRow> BuildRowsForNpc(NpcMapData mapData, BuildInput input)
    {
        var rows = new List<VcRow>();
        var character = _db.FindCharacter(mapData.Name, mapData.Gender, mapData.Race, (int)mapData.Language);
        if (character == null)
            return rows;

        var allVoiceClips = _db.GetVoiceClipsForCharacter(character.Id, 100000);
        if (input.QuestType >= 0)
            allVoiceClips = allVoiceClips.FindAll(vc => vc.QuestType == input.QuestType);

        var byType = new Dictionary<int, List<VoiceClipEntity>>();
        foreach (var vc in allVoiceClips)
        {
            if (!byType.TryGetValue(vc.QuestType, out var list))
            {
                list = new List<VoiceClipEntity>();
                byType[vc.QuestType] = list;
            }
            list.Add(vc);
        }

        var npcKey = mapData.ToString();
        var labels = input.Labels;
        foreach (var (qt, vcs) in byType.OrderBy(kvp => kvp.Key == (int)QuestType.MSQ ? 0 : kvp.Key))
        {
            var label = input.Tab == 1
                ? labels.Chat
                : labels.QuestTypes.TryGetValue(qt, out var typeLabel) ? typeLabel : labels.QuestTypes[(int)QuestType.None];
            var ordered = vcs.OrderByDescending(vc => vc.Timestamp).ToList();
            var savedCount = ordered.Count(vc => _voiceClipManager.HasLocalAudio(vc));
            QuestTypeIcons.TryGetValue(qt, out var iconId);
            rows.Add(new VcRow
            {
                NpcKey = npcKey,
                DetailTitle = $"{mapData.Name} — {label}",
                Label = label,
                Subtitle = $"{ordered.Count} {labels.VoiceClips} | {savedCount} {labels.Generated}",
                IconId = iconId,
                VoiceClips = ordered,
            });
        }

        return rows;
    }

    /// <summary>
    /// Applies the newest finished build with one <c>Options</c> assignment, then scrolls once: to the top, or for a
    /// refresh to the previously first visible NPC (by header text, clamped when it is gone).
    /// </summary>
    private void ApplyBuildResult()
    {
        BuildResult? result;
        lock (_resultLock)
        {
            result = _pendingResult;
            _pendingResult = null;
        }
        if (result == null || result.Number != _buildNumber) return;
        _inFlightToTop = false;

        var tree = _treePanels[result.Tab];
        if (tree == null) return;

        var target = 0;
        if (result.KeepPosition)
        {
            var oldFirst = _scrollViews[result.Tab].FirstVisible;
            var oldKey = FirstVisibleHeaderText(tree);
            var newIndex = oldKey == null ? -1 : IndexOfHeader(result.Options.Keys, oldKey);
            target = newIndex >= 0 ? newIndex : VcmTreeView.ClampFirstHeader(oldFirst, result.Options.Count);
        }

        tree.Options = result.Options;
        // The setter may have rebuilt the header node pool — recolor the category labels to match
        // the plugin's normal labels (they default to the native journal-header brown).
        RecolorTreeHeaders(tree);
        _scrollViews[result.Tab].ScrollTo(target);
    }

    private static int IndexOfHeader(IEnumerable<ReadOnlySeString> keys, string text)
    {
        var i = 0;
        foreach (var key in keys)
        {
            if (key.ExtractText() == text) return i;
            i++;
        }
        return -1;
    }

    /// <summary>
    /// One VCM tree as the E2E stage reads and scrolls it: rows = NPC headers. Reads the tree at call time
    /// (<c>OnSetup</c> replaces it on every open). <see cref="ScrollTo"/> is exact only while no header above
    /// the target is collapsed (see <see cref="VcmTreeView.ScrollOffset"/>); the E2E walk runs on a fresh window.
    /// </summary>
    private sealed class TreeScrollView(NativeVoiceClipManagerWindow window, int tab) : E2eUi.IListScrollView
    {
        private TreeListNode<VcRow, VoiceClipRowNode>? Tree => window._treePanels[tab];

        public int Total => Tree?.Options.Count ?? 0;

        public int FirstVisible
        {
            get
            {
                if (Tree is not { } tree) return -1;
                var text = FirstVisibleHeaderText(tree);
                return text == null ? -1 : IndexOfHeader(tree.Options.Keys, text);
            }
        }

        public int VisibleRows => Tree is { } tree ? HeaderNodes(tree).Count(h => h.Node.IsVisible) : 0;

        public void ScrollTo(int firstRow)
        {
            if (Tree is not { } tree) return;
            var counts = tree.Options.Values.Select(rows => rows.Count).ToList();
            var bar = tree.ScrollBarNode;
            bar.ScrollPosition = VcmTreeView.ScrollOffset(counts, firstRow,
                VcmTreeView.HeaderHeight, VoiceClipRowNode.ItemHeight, tree.ItemSpacing);
            // The setter clamps to the bar's maximum: the read-back value decides what the tree shows.
            bar.OnScrollChanged?.Invoke((int)bar.ScrollPosition);
            window._collisionListStale = true;
        }
    }

    // Bulk "Generate All Unsaved" — fully disabled in None mode (no backend to call), so the click
    // is swallowed by ATK instead of running through the no-op generation gate. NodeState does the
    // dim + disable together and only writes on a change. Per-clip buttons live in the detail window.
    private void UpdateGenAllButtonState(bool liveGen)
        => NodeState.SetEnabled(_genAllToggleButton, liveGen);

    private void UpdateStatusBar()
    {
        if (_statusBar == null) return;

        // Backend reachability label (bottom-left). In None mode there is no backend to
        // ping — show a neutral "Audio Files Only" instead of the misleading "online" the
        // ping returns by design (see BackendService.PingBackendAsync). Otherwise: cached
        // for 30s so this is cheap to call repeatedly; if no cached value yet, kick off
        // an async check.
        if (_backendStatusLabel != null)
        {
            if (!_config.HasLiveGeneration)
            {
                _backendStatusLabel.String = Loc.S("Audio Files Only");
                _backendStatusLabel.TextColor = new System.Numerics.Vector4(0.75f, 0.75f, 0.75f, 1f); // neutral grey
            }
            else
            {
                var reachability = _backend.CachedReachability;
                if (reachability == null)
                    _ = _backend.IsBackendReachableAsync();
                _backendStatusLabel.String = reachability switch
                {
                    true => Loc.S("Backend: online"),
                    false => Loc.S("Backend: offline"),
                    _ => Loc.S("Backend: checking..."),
                };
                // FFXIV's color codes via UI ATK: tint via TextColor (RGBA Vector4).
                _backendStatusLabel.TextColor = reachability == false
                    ? new System.Numerics.Vector4(1.0f, 0.4f, 0.4f, 1f)   // red-ish for offline
                    : new System.Numerics.Vector4(0.6f, 0.85f, 0.6f, 1f); // greenish for online/checking
            }
        }

        // Harvest progress lives in the Game Data Tools window now; this status bar is
        // reserved for voice clip generation totals.
        var isGenerating = _genAllRunning || _voiceClipManager.IsGenerating;
        var questLabel = _questTypeLabels != null && _selectedQuestType >= 0
            ? _questTypeLabels[Array.IndexOf(QuestTypeValues, _selectedQuestType)]
            : (_questTypeLabels != null ? _questTypeLabels[0] : Loc.S("All"));
        _statusBar.ActionText = isGenerating
            ? (_voiceClipManager.IsWaitingForLive ? VoiceClipGenerationText.WaitingForLiveText : Loc.S("Generating voice clips..."))
            : _genAllResultText ?? string.Format(Loc.S("{0} generation progress"), questLabel);

        // Show overall generated/total counts — computed on background thread
        _statusUpdateCounter++;
        var updateInterval = isGenerating ? 10 : 60;
        if ((_statusForceRecompute || _statusUpdateCounter >= updateInterval) && !_statusCalcRunning)
        {
            _statusUpdateCounter = 0;
            _statusForceRecompute = false;
            _statusCalcRunning = true;
            var langInt = (int)_clientState.ClientLanguage;
            var playerId = (long)_gameObjects.LocalPlayerContentId;
            int? questFilter = _selectedQuestType >= 0 ? _selectedQuestType : null;
            var contextType = _activeTab == 0 ? "npc" : "player";
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var (clips, saved) = _db.GetClipTotalsForLanguage(langInt, contextType, playerId, questFilter);
                    _statusTotalClips = clips;
                    _statusTotalSaved = saved;
                }
                finally
                {
                    _statusCalcRunning = false;
                }
            });
        }

        var tc = _statusTotalClips;
        var ts = _statusTotalSaved;
        var fraction = tc > 0 ? (float)ts / tc : 0f;
        _statusBar.SetProgress(fraction, $"{ts}/{tc}");
    }

    // Quest type icon IDs (FFXIV quest marker icons)
    private static readonly Dictionary<int, uint> QuestTypeIcons = new()
    {
        { (int)QuestType.None, 61502 },       // Chat bubble icon
        { (int)QuestType.MSQ, 71201 },        // Meteor (MSQ)
        { (int)QuestType.SideQuest, 71221 },  // ! (side quest)
        { (int)QuestType.Unlock, 71341 },     // Blue + (unlock)
        { (int)QuestType.BeastTribe, 71221 }, // ! (beast tribe)
        { (int)QuestType.Repeatable, 71261 }, // Repeatable
        { (int)QuestType.Event, 71221 },      // ! (event)
    };

    private static string GetQuestTypeLabel(int questType) => questType switch
    {
        (int)QuestType.MSQ => Loc.S("Main Scenario"),
        (int)QuestType.SideQuest => Loc.S("Side Quest"),
        (int)QuestType.Unlock => Loc.S("Unlock / Class Quest"),
        (int)QuestType.BeastTribe => Loc.S("Beast Tribe"),
        (int)QuestType.Repeatable => Loc.S("Repeatable"),
        (int)QuestType.Event => Loc.S("Seasonal Event"),
        _ => Loc.S("Non-Quest Dialog"),
    };

    // ── Helpers ──────────────────────────────────────────────

    // KTK's TreeListNode renders category headers via an internal ToggleableHeaderNode whose label
    // defaults to ColorHelper.GetColor(1) (the native journal-header brown). We want them to match
    // the plugin's normal labels (LabelColor = GetColor(50)). The header nodes live in a private list
    // with no public accessor and the node type is internal, so reach them via reflection and set the
    // public LabelTextNode.TextColor. Fails soft (no-op) if the KTK internals ever change — headers
    // just keep their default color, no crash. Reapplied after every Options assignment since the
    // setter may rebuild the header pool.
    private static readonly System.Reflection.PropertyInfo? HeaderNodesProp =
        typeof(TreeListNode<VcRow, VoiceClipRowNode>).GetProperty(
            "HeaderNodes",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
    private static System.Reflection.PropertyInfo? _headerLabelProp;

    /// <summary>The tree's pooled header nodes with their label, in pool order (= top to bottom when shown).</summary>
    private static List<(NodeBase Node, TextNode Label)> HeaderNodes(TreeListNode<VcRow, VoiceClipRowNode> tree)
    {
        var result = new List<(NodeBase, TextNode)>();
        if (HeaderNodesProp?.GetValue(tree) is not System.Collections.IEnumerable headers) return result;
        foreach (var header in headers)
        {
            if (header is not NodeBase node) continue;
            _headerLabelProp ??= header.GetType().GetProperty("LabelTextNode");
            if (_headerLabelProp?.GetValue(header) is TextNode label)
                result.Add((node, label));
        }
        return result;
    }

    private static void RecolorTreeHeaders(TreeListNode<VcRow, VoiceClipRowNode> tree)
    {
        foreach (var (_, label) in HeaderNodes(tree))
            label.TextColor = LabelColor;
    }

    private static string? FirstVisibleHeaderText(TreeListNode<VcRow, VoiceClipRowNode> tree)
    {
        foreach (var (node, label) in HeaderNodes(tree))
            if (node.IsVisible)
                return label.String.ExtractText();
        return null;
    }

    private void OpenNpcEdit(NpcMapData mapData)
    {
        // Close any existing edit popup before opening a new one.
        _npcEditWindow?.Dispose();
        _npcEditWindow = new NativeNpcEditWindow(mapData, _npcData, _log, _config, OnNpcEdited, _db,
            _gameVoiceCharacters, _gameVoiceLookup, _openGameVoiceCharacter, _showGameVoiceCharacters)
        {
            InternalName = OwnedWindowIds.NpcEdit,
            Title = $"{Loc.S("Edit Character")}: {mapData.Name}",
            Size = new Vector2(420, 460),
        };
        _npcEditWindow.Open();
    }

    private void OnNpcEdited()
    {
        _refreshRequested = true;
        _statusForceRecompute = true;
    }

    public override void Dispose()
    {
        try { _voiceClipManager.VoiceClipUpdated -= _onVoiceClipUpdated; } catch { }
        try { _db.VoiceClipLogged -= _onVoiceClipLogged; } catch { }
        CancelBuild();
        // Close before dispose: NativeAddon.Close() is async (framework-thread queued),
        // so calling Close()→Dispose() explicitly gives the ATK detach a chance to start
        // before managed cleanup runs. Reduces dangling-pointer crashes on plugin unload.
        try { if (_npcEditWindow?.IsOpen == true) _npcEditWindow.Close(); } catch { }
        try { _npcEditWindow?.Dispose(); } catch { }
        _npcEditWindow = null;
        base.Dispose();
    }
}
