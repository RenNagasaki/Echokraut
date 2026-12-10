using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Helper.Functional.GameVoice;
using Echokraut.Localization;
using Echokraut.Services;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Echotools.Logging.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

/// <summary>
/// One game-voice character: display name, disabled, comment, reset / delete / hide / drop own copy, conflicts and
/// effective tokens (tab Character); npc ids with an inline pick list from <see cref="IGameVoiceCharacterLookup.SearchNpcs"/>;
/// names with the "owns no tokens" mark; tokens with an inline pick list (clip count, sample TEXTS, current owner; picking
/// moves the token, "No game voice" ignores it); context names (with "use the current quest"); splits per language. Every
/// change is one <see cref="IGameVoiceCharacterService.Apply"/> off the frame thread; <c>Changed</c> only sets a flag.
/// With the opt-in off the token parts show a hint, everything else stays editable. Text and ids only, no game audio.
/// </summary>
public sealed unsafe class NativeGameVoiceCharacterDetailWindow : NativeAddon, E2eUi.IE2eSweepable
{
    private const int NpcSearchMax = 200;
    private const int NameLookupMax = 200;
    private static readonly string[] TabIds = ["character", "npc-ids", "names", "tokens", "context-names", "splits"];
    private static readonly string[] TabLabels = ["Character", "NPC ids", "Names", "Tokens", "Context names", "Splits"];
    private static readonly ClientLanguage[] AllLanguages =
        [ClientLanguage.English, ClientLanguage.German, ClientLanguage.French, ClientLanguage.Japanese];

    private readonly IGameVoiceCharacterService _characters;
    private readonly IGameVoiceCharacterLookup _lookup;
    private readonly IClientState _clientState;
    private readonly ILogService _log;
    private readonly Action<string, string> _showFullText;
    private readonly TimeProvider _time;
    private readonly Action _onChanged;

    // Subject: set by ShowCharacter (possibly from another window's click), applied in OnUpdate.
    private volatile string? _characterId;
    private volatile bool _subjectChanged;
    private volatile bool _dirty;
    private volatile bool _closeRequested;
    private volatile string? _status;

    // Results of the background lookups, applied in OnUpdate.
    private volatile IReadOnlyList<string>? _effectiveTokens;
    private volatile IReadOnlyList<GameVoiceTokenInfo>? _tokenInfos;
    private volatile IReadOnlyList<GameVoiceNpcInfo>? _npcResults;
    private volatile bool _lookupResultReady;
    private volatile bool _npcResultReady;
    private volatile bool _namesRefresh;
    private readonly ConcurrentDictionary<string, GameVoiceNameOwnership> _nameOwnership = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<uint, string> _npcNames = new();
    private CancellationTokenSource? _lookupCts;
    private int _lookupNumber;

    private TabBarNode? _tabBar;
    private readonly List<NodeBase>[] _tabNodes = Enumerable.Range(0, TabIds.Length).Select(_ => new List<NodeBase>()).ToArray();
    private readonly List<Func<bool, bool>>[] _tabLists = Enumerable.Range(0, TabIds.Length).Select(_ => new List<Func<bool, bool>>()).ToArray();
    private int _activeTab;
    private bool _collisionListStale;

    private TextNode? _headerLabel;
    private TextNode? _statusLabel;
    private TextInputNode? _displayNameInput;
    private CheckboxNode? _disabledCheck;
    private CheckboxNode? _showAllTokensCheck;
    private bool _showAllTokens;
    private TextInputNode? _commentInput;
    private TextButtonNode? _resetButton;
    private TextButtonNode? _deleteButton;
    private TextButtonNode? _hideButton;
    private TextButtonNode? _dropCopyButton;
    private TextNode? _conflictsLabel;
    private TextNode? _effectiveLabel;
    private TextNode? _tokensEffectiveLabel;
    private TextInputNode? _npcSearchInput;
    private TextInputNode? _tokenSearchInput;
    private StringDropDownNode? _contextLanguageDropDown;
    private TextButtonNode? _useQuestButton;
    private TextInputNode? _contextQuestInput;
    private readonly TextNode?[] _splitLabels = new TextNode?[GameVoiceCharacterEdits.Languages.Count];
    private readonly string[] _splitInputs = new string[GameVoiceCharacterEdits.Languages.Count];

    private readonly GameVoiceRowList<GameVoiceRowNode1> _npcList = new();
    private readonly GameVoiceRowList<GameVoiceRowNode1> _npcPickList = new();
    private readonly GameVoiceRowList<GameVoiceRowNode1> _nameList = new();
    private readonly GameVoiceRowList<GameVoiceRowNode1> _tokenList = new();
    private readonly GameVoiceRowList<GameVoiceRowNode2> _tokenPickList = new();
    private readonly GameVoiceRowList<GameVoiceRowNode1> _contextList = new();

    private string _displayName = "";
    private string _comment = "";
    private string _newName = "";
    private string _npcSearch = "";
    private string _tokenSearch = "";
    private string _ctxName = "";
    private string _ctxLanguage = "";
    private string _ctxQuests = "";
    private string _ctxFrom = "";
    private string _ctxTo = "";
    private DateTimeOffset? _npcSearchPendingSince;
    private DateTimeOffset? _tokenSearchPendingSince;
    private string _appliedTitle = "";

    public NativeGameVoiceCharacterDetailWindow(
        IGameVoiceCharacterService characters,
        IGameVoiceCharacterLookup lookup,
        IClientState clientState,
        ILogService log,
        Action<string, string> showFullText,
        TimeProvider? timeProvider = null)
    {
        _characters = characters;
        _lookup = lookup;
        _clientState = clientState;
        _log = log;
        _showFullText = showFullText;
        _time = timeProvider ?? TimeProvider.System;
        Array.Fill(_splitInputs, "");
        _onChanged = () => _dirty = true;
        // Subscribed for the window's lifetime: OnFinalize runs on every close.
        _characters.Changed += _onChanged;
    }

    /// <summary>
    /// Shows <paramref name="characterId"/>. Called from other windows' clicks, possibly while this one is closed and
    /// before its <c>OnSetup</c>: only stores the id, <c>OnUpdate</c> fills the nodes.
    /// </summary>
    public void ShowCharacter(string characterId)
    {
        if (characterId != _characterId) _showAllTokens = false;
        _characterId = characterId;
        _subjectChanged = true;
        if (!IsOpen) Open();
    }

    /// <summary>
    /// E2E stage <c>ui</c>: every tab (what its click does), the lists, the context-language dropdown opened and closed, the
    /// sample texts of the first visible token. Search fields and the language pick are controls; nothing here applies an op.
    /// </summary>
    E2eUi.E2eSweepSteps E2eUi.IE2eSweepable.SweepSteps()
    {
        var steps = new E2eUi.E2eSweepSteps();
        for (var i = 0; i < TabIds.Length; i++)
        {
            var index = i;
            steps.Add($"tab:{TabIds[i]}", () => SelectTab(index));
        }
        return steps
            .List("npc-ids", _npcList.ScrollView)
            .List("npc-pick", _npcPickList.ScrollView)
            .List("names", _nameList.ScrollView)
            .List("tokens", _tokenList.ScrollView)
            .List("token-pick", _tokenPickList.ScrollView)
            .List("context-names", _contextList.ScrollView)
            .Add(E2eUi.E2eSweepSteps.TextOpenFirstStep("token-pick"), OpenFirstTokenSamples)
            .DropDown("context-language", _contextLanguageDropDown)
            .Pick("context-language", _contextLanguageDropDown)
            .Type("npc-search", _npcSearchInput)
            .Type("token-search", _tokenSearchInput)
            .Command(OwnedWindowActions.GameVoiceTokenShowAllPrefix, value => SetShowAllTokens(value == "on"));
    }

    protected override void OnSetup(AtkUnitBase* addon, Span<AtkValue> atkValueSpan)
    {
        // The window object outlives a close, its nodes do not: inputs are new and empty, lists need rows again.
        foreach (var nodes in _tabNodes) nodes.Clear();
        foreach (var lists in _tabLists) lists.Clear();
        _newName = _npcSearch = _tokenSearch = _ctxName = _ctxLanguage = _ctxQuests = _ctxFrom = _ctxTo = "";
        Array.Fill(_splitInputs, "");
        _npcSearchPendingSince = _tokenSearchPendingSince = null;
        _npcResults = null;
        _showAllTokens = false;
        _appliedTitle = "";
        _subjectChanged = true;

        var pos = ContentStartPosition;
        var size = ContentSize;
        var w = size.X;
        const float statusH = 34f;
        const float tabH = 30f;

        _headerLabel = Label("", w);
        _headerLabel.AddTextFlags(TextFlags.Ellipsis);
        _headerLabel.Position = pos;
        AddNode(_headerLabel);

        _tabBar = new TabBarNode { Size = new Vector2(w, tabH), Position = pos + new Vector2(0, 22) };
        for (var i = 0; i < TabLabels.Length; i++)
        {
            var index = i;
            _tabBar.AddTab(Loc.S(TabLabels[i]), () => ShowTab(index));
        }
        AddNode(_tabBar);

        var top = pos.Y + 22 + tabH + 6;
        var bottom = pos.Y + size.Y - statusH - 4;
        BuildCharacterTab(pos.X, top, w);
        BuildNpcTab(pos.X, top, w, bottom);
        BuildNamesTab(pos.X, top, w, bottom);
        BuildTokensTab(pos.X, top, w, bottom);
        BuildContextTab(pos.X, top, w, bottom);
        BuildSplitsTab(pos.X, top, w);

        _statusLabel = Label("", w);
        _statusLabel.AddTextFlags(TextFlags.WordWrap | TextFlags.MultiLine);
        _statusLabel.Size = new Vector2(w, statusH);
        _statusLabel.Position = new Vector2(pos.X, pos.Y + size.Y - statusH);
        AddNode(_statusLabel);

        SelectTab(0);
    }

    // ── Tabs ─────────────────────────────────────────────────────────────────

    private T Place<T>(int tab, T node, float x, float y) where T : NodeBase
    {
        node.Position = new Vector2(x, y);
        _tabNodes[tab].Add(node);
        AddNode(node);
        return node;
    }

    private void PlaceList<TU>(int tab, GameVoiceRowList<TU> list, float x, float y, float w, float h, GameVoiceRowContext context,
        string placeholder) where TU : GameVoiceRowNodeBase, KamiToolKit.Core.Interfaces.IListItemNode, new()
    {
        AddNode(list.Build(new Vector2(x, y), new Vector2(w, h), context, placeholder));
        _tabLists[tab].Add(list.SetVisible);
    }

    private void SelectTab(int index)
    {
        _tabBar?.SelectTab(Loc.S(TabLabels[index]));
        ShowTab(index);
    }

    private void ShowTab(int index)
    {
        _activeTab = index;
        ApplyTabVisibility();
        if (index == 3 && _tokenInfos == null) _dirty = true;
    }

    // Setting the text of a hidden, so far empty TextNode shows it again in the game (first open: the effective-token
    // and split labels of other tabs overlapped tab 0), so every text update re-applies the active tab.
    private void ApplyTabVisibility()
    {
        for (var i = 0; i < _tabNodes.Length; i++)
        {
            foreach (var node in _tabNodes[i]) SetVisible(node, i == _activeTab);
            foreach (var setVisible in _tabLists[i])
                if (setVisible(i == _activeTab)) _collisionListStale = true;
        }
    }

    private void BuildCharacterTab(float x, float y, float w)
    {
        const int tab = 0;
        Place(tab, Label(Loc.S("Display name"), w), x, y);
        var saveName = Button(Loc.S("Save"), 90, () => Apply(id => GameVoiceCharacterOp.SetDisplayName(id, _displayName)));
        _displayNameInput = Place(tab, Input(Loc.S("Display name"), w - saveName.Width - 8, 80, "", v => _displayName = v), x, y + 20);
        Place(tab, saveName, x + w - saveName.Width, y + 22);
        y += 54;

        _disabledCheck = Place(tab, WithLabelColor(Check(Loc.S("Disabled (no game voice)"), w, false,
            v => Apply(id => GameVoiceCharacterOp.SetDisabled(id, v)))), x, y);
        y += 30;

        Place(tab, Label(Loc.S("Comment"), w), x, y);
        var saveComment = Button(Loc.S("Save"), 90, () => Apply(id => GameVoiceCharacterOp.SetComment(id, _comment)));
        _commentInput = Place(tab, Input(Loc.S("Comment"), w - saveComment.Width - 8, 200, "", v => _comment = v), x, y + 20);
        Place(tab, saveComment, x + w - saveComment.Width, y + 22);
        y += 56;

        _resetButton = Button(Loc.S("Reset to base"), 130, ResetToBase);
        _deleteButton = Button(Loc.S("Delete"), 100, () => DeleteCharacter(GameVoiceCharacterOrigin.Own, GameVoiceCharacterOrigin.BaseRemoved));
        _hideButton = Button(Loc.S("Hide"), 100, () => DeleteCharacter(GameVoiceCharacterOrigin.Base));
        _dropCopyButton = Button(Loc.S("Drop own copy"), 130, () => DeleteCharacter(GameVoiceCharacterOrigin.SupersededByBase));
        var bx = x;
        foreach (var button in new[] { _resetButton, _deleteButton, _hideButton, _dropCopyButton })
        {
            Place(tab, button, bx, y);
            bx += button.Width + 6;
        }
        y += 34;

        _conflictsLabel = Place(tab, WrappedLabel(w, 120), x, y);
        y += 124;
        _effectiveLabel = Place(tab, WrappedLabel(w, 80), x, y);
    }

    private void BuildNpcTab(float x, float y, float w, float bottom)
    {
        const int tab = 1;
        var itemsH = (bottom - y - 34) * 0.4f;
        PlaceList(tab, _npcList, x, y, w, itemsH, new GameVoiceRowContext((row, _) =>
        {
            if (row.Tag is uint npcId) Apply(id => GameVoiceCharacterOp.RemoveNpcId(id, npcId));
        }), Loc.S("No NPC ids."));
        y += itemsH + 4;
        _npcSearchInput = Place(tab, Input(Loc.S("Search NPC name"), w, 60, "", v =>
        {
            _npcSearch = v;
            _npcSearchPendingSince = _time.GetUtcNow();
        }), x, y);
        y += 32;
        PlaceList(tab, _npcPickList, x, y, w, bottom - y, new GameVoiceRowContext((row, _) =>
        {
            if (row.Tag is GameVoiceNpcInfo npc)
            {
                _npcNames[npc.NpcId] = npc.Name;
                Apply(id => GameVoiceCharacterOp.AddNpcId(id, npc.NpcId));
            }
        }), Loc.S("No matching NPCs."));
    }

    private void BuildNamesTab(float x, float y, float w, float bottom)
    {
        const int tab = 2;
        var add = Button(Loc.S("Add"), 90, () => Apply(id => GameVoiceCharacterOp.AddName(id, _newName)));
        Place(tab, Input(Loc.S("New name"), w - add.Width - 8, 60, "", v => _newName = v), x, y);
        Place(tab, add, x + w - add.Width, y + 2);
        y += 34;
        PlaceList(tab, _nameList, x, y, w, bottom - y, new GameVoiceRowContext((row, _) =>
        {
            if (row.Tag is string name) Apply(id => GameVoiceCharacterOp.RemoveName(id, name));
        }), Loc.S("No names."));
    }

    private void BuildTokensTab(float x, float y, float w, float bottom)
    {
        const int tab = 3;
        _tokensEffectiveLabel = Place(tab, WrappedLabel(w, 36), x, y);
        y += 40;
        var itemsH = (bottom - y - 34) * 0.35f;
        PlaceList(tab, _tokenList, x, y, w, itemsH, new GameVoiceRowContext((row, _) =>
        {
            if (row.Tag is string token) Apply(id => GameVoiceCharacterOp.RemoveToken(id, token));
        }), Loc.S("No tokens."));
        y += itemsH + 4;
        const float showAllW = 200f;
        _tokenSearchInput = Place(tab, Input(Loc.S("Search token, text or owner"), w - showAllW - 8, 60, "", v =>
        {
            _tokenSearch = v;
            _tokenSearchPendingSince = _time.GetUtcNow();
        }), x, y);
        _showAllTokensCheck = Place(tab, WithLabelColor(Check(Loc.S("Show all tokens"), showAllW, false, SetShowAllTokens)),
            x + w - showAllW, y + 2);
        y += 32;
        PlaceList(tab, _tokenPickList, x, y, w, bottom - y, new GameVoiceRowContext(OnTokenPick, ShowTokenSamples),
            Loc.S("No matching tokens."));
    }

    private void BuildContextTab(float x, float y, float w, float bottom)
    {
        const int tab = 4;
        var third = (w - 16) / 3;
        Place(tab, Label(Loc.S("Name"), third), x, y);
        Place(tab, Label(Loc.S("Language"), third), x + third + 8, y);
        Place(tab, Label(Loc.S("Quest ids (comma-separated)"), third), x + 2 * (third + 8), y);
        y += 20;
        Place(tab, Input(Loc.S("Name"), third, 60, "", v => _ctxName = v), x, y);
        _contextLanguageDropDown = new StringDropDownNode { Size = new Vector2(third, 26), Options = [] };
        var anyLabel = Loc.S("Any");
        _contextLanguageDropDown.Options = new List<string> { anyLabel }.Concat(GameVoiceCharacterEdits.Languages).ToList();
        _contextLanguageDropDown.SelectedOption = anyLabel;
        _contextLanguageDropDown.LabelNode.String = anyLabel;
        _contextLanguageDropDown.OnOptionSelected = option => _ctxLanguage = option == anyLabel ? "" : option;
        Place(tab, _contextLanguageDropDown, x + third + 8, y + 1);
        _contextQuestInput = Place(tab, Input(Loc.S("Quest ids (comma-separated)"), third, 60, "", v => _ctxQuests = v),
            x + 2 * (third + 8), y);
        y += 32;
        Place(tab, Label(Loc.S("From patch"), third), x, y);
        Place(tab, Label(Loc.S("Until before patch"), third), x + third + 8, y);
        y += 20;
        Place(tab, Input("06100", third, 5, "", v => _ctxFrom = v), x, y);
        Place(tab, Input("07000", third, 5, "", v => _ctxTo = v), x + third + 8, y);
        _useQuestButton = Button(Loc.S("Use the current quest"), 150, UseCurrentQuest);
        var add = Button(Loc.S("Add"), 80, AddContextName);
        Place(tab, _useQuestButton, x + 2 * (third + 8), y + 2);
        Place(tab, add, x + w - add.Width, y + 2);
        y += 36;
        PlaceList(tab, _contextList, x, y, w, bottom - y, new GameVoiceRowContext((row, _) =>
        {
            if (row.Tag is GameVoiceCharacterContextName contextName) Apply(id => GameVoiceCharacterOp.RemoveContextName(id, contextName));
        }), Loc.S("No context names."));
    }

    private void BuildSplitsTab(float x, float y, float w)
    {
        const int tab = 5;
        var info = Place(tab, WrappedLabel(w, 36), x, y);
        info.String = Loc.S("Voice-actor splits per dub language: the first patch of each new actor, e.g. 06100.");
        y += 42;
        for (var i = 0; i < GameVoiceCharacterEdits.Languages.Count; i++)
        {
            var index = i;
            var language = GameVoiceCharacterEdits.Languages[i];
            var set = Button(Loc.S("Set"), 70, () => Apply(id => GameVoiceCharacterOp.SetSplit(id, language,
                GameVoiceCharacterListView.ParsePatches(_splitInputs[index]))));
            var none = Button(Loc.S("No split"), 90, () => Apply(id => GameVoiceCharacterOp.SetSplit(id, language, Array.Empty<string>())));
            var back = Button(Loc.S("Back to base"), 110, () => Apply(id => GameVoiceCharacterOp.ClearSplit(id, language)));
            var labelW = w * 0.35f;
            var inputW = w - labelW - set.Width - none.Width - back.Width - 32;
            _splitLabels[i] = Place(tab, Label("", labelW), x, y + 5);
            _splitLabels[i]!.AddTextFlags(TextFlags.Ellipsis);
            Place(tab, Input(Loc.S("Patches"), inputW, 60, "", v => _splitInputs[index] = v), x + labelW + 8, y);
            var bx = x + labelW + 8 + inputW + 8;
            foreach (var button in new[] { set, none, back })
            {
                Place(tab, button, bx, y + 2);
                bx += button.Width + 8;
            }
            y += 34;
        }
    }

    private static TextNode WrappedLabel(float w, float h)
    {
        var node = Label("", w);
        node.AddTextFlags(TextFlags.WordWrap | TextFlags.MultiLine);
        node.Size = new Vector2(w, h);
        return node;
    }

    // ── Frame ────────────────────────────────────────────────────────────────

    protected override void OnUpdate(AtkUnitBase* addon)
    {
        ScreenClampHelper.ClampToScreen(addon, Size);

        if (_closeRequested)
        {
            _closeRequested = false;
            Close();
            return;
        }

        var subjectChanged = _subjectChanged;
        if (subjectChanged || _dirty)
        {
            _subjectChanged = false;
            _dirty = false;
            _namesRefresh = false;
            Refresh(subjectChanged);
            StartLookups();
        }
        else if (_namesRefresh)
        {
            _namesRefresh = false;
            Refresh(newSubject: false);
        }

        if (_lookupResultReady)
        {
            _lookupResultReady = false;
            ApplyLookups(toTop: false);
        }
        else if (VcmTreeView.IsDue(_tokenSearchPendingSince, _time.GetUtcNow(), VcmTreeView.SearchDelay))
        {
            _tokenSearchPendingSince = null;
            ApplyLookups(toTop: true);
        }

        if (VcmTreeView.IsDue(_npcSearchPendingSince, _time.GetUtcNow(), VcmTreeView.SearchDelay))
        {
            _npcSearchPendingSince = null;
            StartNpcSearch();
        }
        if (_npcResultReady)
        {
            _npcResultReady = false;
            ApplyNpcResults();
        }

        if (_status is { } status && _statusLabel != null)
        {
            _status = null;
            _statusLabel.String = status;
        }

        Dim(_useQuestButton, GameVoiceCharacterListView.IsQuestContext(_lookup.LastLineContext(_clientState.ClientLanguage)));

        _npcList.Hover();
        _npcPickList.Hover();
        _nameList.Hover();
        _tokenList.Hover();
        _tokenPickList.Hover();
        _contextList.Hover();

        if (_collisionListStale)
        {
            _collisionListStale = false;
            addon->UpdateCollisionNodeList(false);
        }
    }

    private GameVoiceCharacter? Subject(GameVoiceCharacterSet set) => _characterId is { } id ? set.Find(id) : null;

    /// <summary>Fills every node from the current set; a new subject also refills the inputs and scrolls the lists up.</summary>
    private void Refresh(bool newSubject)
    {
        var set = _characters.Current;
        var c = Subject(set);
        if (c == null)
        {
            if (_headerLabel != null) _headerLabel.String = Loc.S("This game voice character no longer exists.");
            return;
        }

        var title = string.Format(CultureInfo.InvariantCulture, Loc.S("Game voice character: {0}"), c.DisplayName);
        if (title != _appliedTitle)
        {
            _appliedTitle = title;
            Title = title;
        }
        if (_headerLabel != null)
            _headerLabel.String = string.Format(CultureInfo.InvariantCulture, Loc.S("Id: {0} · {1}"), c.Id, GameVoiceCharacterListView.OriginText(c));

        if (newSubject)
        {
            _displayName = c.DisplayName;
            _comment = c.Comment;
            if (_displayNameInput != null) _displayNameInput.String = c.DisplayName;
            if (_commentInput != null) _commentInput.String = c.Comment;
            _effectiveTokens = null;
            _tokenInfos = null;
            _nameOwnership.Clear();
        }
        _disabledCheck?.SetValueSilent(c.Disabled);
        if (newSubject) _showAllTokensCheck?.SetValueSilent(_showAllTokens);

        Dim(_resetButton, CanReset(c));
        Dim(_deleteButton, c.Origin is GameVoiceCharacterOrigin.Own or GameVoiceCharacterOrigin.BaseRemoved);
        Dim(_hideButton, c.Origin == GameVoiceCharacterOrigin.Base && !c.Deleted);
        Dim(_dropCopyButton, c.Origin == GameVoiceCharacterOrigin.SupersededByBase);

        var conflicts = GameVoiceCharacterListView.ConflictsOf(set, c.Id);
        if (_conflictsLabel != null)
            _conflictsLabel.String = conflicts.Count == 0
                ? Loc.S("Conflicts: none")
                : Loc.S("Conflicts:") + "\n" + string.Join("\n", conflicts.Select(x => "- " + GameVoiceCharacterListView.ConflictText(x, set)));

        var remove = Loc.S("Remove");
        var usableNpcIds = set.UsableNpcIdsOf(c.Id).ToHashSet();
        _npcList.SetRows(c.NpcIds.Select(i => new GameVoiceListRow(
                i.Value.ToString(CultureInfo.InvariantCulture) + (_npcNames.TryGetValue(i.Value, out var n) ? "  " + n : ""),
                ItemDetail(i.Origin, !c.IsActive || usableNpcIds.Contains(i.Value)), remove, Tag: i.Value)).ToList(), newSubject);

        var usableNames = set.UsableNamesOf(c.Id).ToHashSet(StringComparer.Ordinal);
        _nameList.SetRows(c.Names.Select(i =>
        {
            var normalized = VoiceExtractKey.Normalize(i.Value);
            var generic = set.IsGenericName(i.Value);
            var mark = GameVoiceCharacterListView.NameMark(generic, c.IsActive && !generic && !usableNames.Contains(i.Value),
                _nameOwnership.GetValueOrDefault(normalized));
            var detail = GameVoiceCharacterListView.ItemOriginText(i.Origin) + (mark.Length > 0 ? " · " + mark : "");
            return new GameVoiceListRow(i.Value, detail, remove, Tag: i.Value);
        }).ToList(), newSubject);

        var usableTokens = set.UsableTokensOf(c.Id).ToHashSet(StringComparer.Ordinal);
        _tokenList.SetRows(c.Tokens.Select(i => new GameVoiceListRow(i.Value,
            set.IsIgnoredToken(i.Value)
                ? GameVoiceCharacterListView.ItemOriginText(i.Origin) + " · " + Loc.S("No game voice")
                : ItemDetail(i.Origin, !c.IsActive || usableTokens.Contains(i.Value)),
            remove, Tag: i.Value)).ToList(), newSubject);

        var conflictedContext = conflicts.Where(x => !x.IsWarning).SelectMany(x => x.Items)
            .Where(i => i.CharacterId == c.Id).Select(i => i.ItemKey).ToHashSet(StringComparer.Ordinal);
        _contextList.SetRows(c.ContextNames.Select(i => new GameVoiceListRow(
            GameVoiceCharacterListView.ContextNameText(i.Value),
            ItemDetail(i.Origin, !conflictedContext.Contains(i.Value.MatchKey())), remove, Tag: i.Value)).ToList(), newSubject);

        for (var i = 0; i < _splitLabels.Length; i++)
            if (_splitLabels[i] is { } label) label.String = GameVoiceCharacterListView.SplitText(c, GameVoiceCharacterEdits.Languages[i]);

        ApplyLookups(newSubject);
    }

    private static string ItemDetail(GameVoiceItemOrigin origin, bool usable) =>
        GameVoiceCharacterListView.ItemOriginText(origin) + (usable ? "" : " · " + Loc.S("conflict"));

    private static bool CanReset(GameVoiceCharacter c) =>
        c.HasDelta && c.Origin is GameVoiceCharacterOrigin.Base or GameVoiceCharacterOrigin.BaseRemoved;

    /// <summary>Unassigned tokens only, or every token (to correct a wrong assignment).</summary>
    private void SetShowAllTokens(bool showAll)
    {
        _showAllTokens = showAll;
        _showAllTokensCheck?.SetValueSilent(showAll);
        ApplyLookups(toTop: true);
    }

    /// <summary>Effective tokens, the token pick list and the name marks from the last background lookup.</summary>
    private void ApplyLookups(bool toTop)
    {
        var set = _characters.Current;
        var available = _lookup.IsAvailable;
        var effective = _effectiveTokens;
        var effectiveText = !available
            ? Loc.S(GameVoiceCharacterListView.OptInHint)
            : effective is { Count: > 0 }
                ? string.Format(CultureInfo.InvariantCulture, Loc.S("Effective tokens: {0}"), string.Join(", ", effective))
                : Loc.S("Effective tokens: none");
        if (_effectiveLabel != null) _effectiveLabel.String = effectiveText;
        if (_tokensEffectiveLabel != null) _tokensEffectiveLabel.String = effectiveText;

        var assign = Loc.S("Assign");
        var ignore = Loc.S("No game voice");
        var infos = available ? _tokenInfos : null;
        var rows = infos == null
            ? new List<GameVoiceListRow>()
            : GameVoiceCharacterListView.FilterTokens(infos, _tokenSearch, set, _showAllTokens)
                .Select(t => new GameVoiceListRow(t.Token, GameVoiceCharacterListView.TokenDetail(t, set),
                    t.ExplicitOwnerId == _characterId ? null : assign, t.Ignored ? null : ignore, t))
                .ToList();
        var placeholder = !available
            ? Loc.S(GameVoiceCharacterListView.OptInHint)
            : GameVoiceCharacterListView.TokenPlaceholder(
                infos == null || _showAllTokens ? 0 : GameVoiceCharacterListView.HiddenAssignedMatches(infos, _tokenSearch, set));
        _tokenPickList.SetRows(rows, toTop, placeholder);
        ApplyTabVisibility();
    }

    // ── Background lookups (text and ids only) ───────────────────────────────

    private void StartLookups()
    {
        if (Subject(_characters.Current) is not { } c) return;
        _lookupCts?.Cancel();
        _lookupCts?.Dispose();
        _lookupCts = new CancellationTokenSource();
        var ct = _lookupCts.Token;
        var number = ++_lookupNumber;
        var language = _clientState.ClientLanguage;
        var id = c.Id;
        var names = c.Names.Select(n => n.Value).ToList();
        var withTokens = _activeTab == 3 || _tokenInfos != null;
        // GetResult, not await: C# forbids await in this unsafe class; this runs on a pool thread.
        Task.Run(() =>
        {
            try
            {
                foreach (var name in names)
                {
                    ct.ThrowIfCancellationRequested();
                    var normalized = VoiceExtractKey.Normalize(name);
                    if (_nameOwnership.ContainsKey(normalized)) continue;
                    var ids = _lookup.NpcIdsForName(name);
                    var rows = ids.Count == 0
                        ? new List<GameVoiceNpcInfo>()
                        : AllLanguages.SelectMany(l => _lookup.SearchNpcs(name, l, NameLookupMax)).ToList();
                    _nameOwnership[normalized] = GameVoiceCharacterListView.NameOwnership(ids, rows);
                    // The marks live in the name rows: refill them, without a new lookup.
                    _namesRefresh = true;
                }
                var effective = _lookup.TokensOfCharacterAsync(id, language, ct).GetAwaiter().GetResult();
                var infos = withTokens ? _lookup.GetTokensAsync(language, ct).GetAwaiter().GetResult() : null;
                if (number != _lookupNumber) return;
                _effectiveTokens = effective;
                if (infos != null) _tokenInfos = infos;
                _lookupResultReady = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _log.Warning(nameof(StartLookups), ex.Message, new EKEventId(0, TextSource.None));
            }
        }, ct);
    }

    private void StartNpcSearch()
    {
        var query = _npcSearch.Trim();
        var language = _clientState.ClientLanguage;
        if (query.Length == 0)
        {
            _npcResults = Array.Empty<GameVoiceNpcInfo>();
            _npcResultReady = true;
            return;
        }
        Task.Run(() =>
        {
            try
            {
                var results = _lookup.SearchNpcs(query, language, NpcSearchMax);
                foreach (var r in results) _npcNames.TryAdd(r.NpcId, r.Name);
                if (!string.Equals(query, _npcSearch.Trim(), StringComparison.Ordinal)) return;
                _npcResults = results;
                _npcResultReady = true;
            }
            catch (Exception ex)
            {
                _log.Warning(nameof(StartNpcSearch), ex.Message, new EKEventId(0, TextSource.None));
            }
        });
    }

    private void ApplyNpcResults()
    {
        var c = Subject(_characters.Current);
        var own = c?.NpcIds.Select(i => i.Value).ToHashSet() ?? new HashSet<uint>();
        var add = Loc.S("Add");
        var rows = (_npcResults ?? Array.Empty<GameVoiceNpcInfo>())
            .Select(r => new GameVoiceListRow(r.Name,
                r.NpcId.ToString(CultureInfo.InvariantCulture) + (r.EnglishName.Length > 0
                    ? " · " + string.Format(CultureInfo.InvariantCulture, Loc.S("English: {0}"), r.EnglishName) : ""),
                own.Contains(r.NpcId) ? null : add, Tag: r))
            .ToList();
        _npcPickList.SetRows(rows, toTop: true);
    }

    // ── Actions ──────────────────────────────────────────────────────────────

    private void OnTokenPick(GameVoiceListRow row, int button)
    {
        if (row.Tag is not GameVoiceTokenInfo info) return;
        if (button == 1) Apply(id => GameVoiceCharacterOp.AddToken(id, info.Token));
        else Apply(_ => GameVoiceCharacterOp.IgnoreToken(info.Token));
    }

    private void ShowTokenSamples(GameVoiceListRow row)
    {
        if (row.Tag is GameVoiceTokenInfo info)
            _showFullText($"{info.Token} · {Loc.S("Sample texts")}", string.Join("\n\n", info.SampleTexts));
    }

    private void OpenFirstTokenSamples()
    {
        if (_tokenPickList.FirstVisibleRow() is { } row) ShowTokenSamples(row);
    }

    private void UseCurrentQuest()
    {
        var context = _lookup.LastLineContext(_clientState.ClientLanguage);
        if (!GameVoiceCharacterListView.IsQuestContext(context))
        {
            _status = Loc.S("Speak a line of a quest first: the last line has no quest.");
            return;
        }
        _ctxQuests = context!.QuestId.ToString(CultureInfo.InvariantCulture);
        if (_contextQuestInput != null) _contextQuestInput.String = _ctxQuests;
    }

    private void AddContextName()
    {
        var quests = GameVoiceCharacterListView.ParseIds(_ctxQuests);
        if (quests == null)
        {
            _status = GameVoiceCharacterListView.OpErrorText(GameVoiceCharacterOpError.InvalidQuestId);
            return;
        }
        var contextName = new GameVoiceCharacterContextName
        {
            Name = _ctxName,
            Language = _ctxLanguage,
            QuestIds = quests,
            FromPatch = _ctxFrom.Trim(),
            ToPatch = _ctxTo.Trim(),
        };
        Apply(id => GameVoiceCharacterOp.AddContextName(id, contextName));
    }

    private void ResetToBase()
    {
        if (_characterId is not { } id || Subject(_characters.Current) is not { } c || !CanReset(c)) return;
        Run(() => _characters.ResetToBase(id));
    }

    /// <summary>Delete (own, base removed), hide (base) or drop own copy (superseded); closes when the character is gone.</summary>
    private void DeleteCharacter(params GameVoiceCharacterOrigin[] origins)
    {
        if (_characterId is not { } id || Subject(_characters.Current) is not { } c || !origins.Contains(c.Origin)) return;
        if (c.Origin == GameVoiceCharacterOrigin.Base && c.Deleted) return;
        var closes = c.Origin != GameVoiceCharacterOrigin.Base;
        Run(() =>
        {
            var result = _characters.Apply(GameVoiceCharacterOp.Delete(id));
            if (result.Success && closes) _closeRequested = true;
            return result;
        });
    }

    private void Apply(Func<string, GameVoiceCharacterOp> build)
    {
        if (_characterId is not { } id) return;
        var op = build(id);
        Run(() => _characters.Apply(op));
    }

    private void Run(Func<GameVoiceCharacterOpResult> action)
    {
        Task.Run(() =>
        {
            try
            {
                _status = GameVoiceCharacterListView.OpErrorText(action().Error);
            }
            catch (Exception ex)
            {
                _log.Error(nameof(NativeGameVoiceCharacterDetailWindow), ex.ToString(), new EKEventId(0, TextSource.None));
                _status = Loc.S("Failed — see logs");
            }
        });
    }

    public override void Dispose()
    {
        try { _characters.Changed -= _onChanged; } catch { }
        try { _lookupCts?.Cancel(); _lookupCts?.Dispose(); } catch { }
        base.Dispose();
    }
}
