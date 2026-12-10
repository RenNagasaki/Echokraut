using System;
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
/// Game-voice characters: every merged character plus every speaker whose tokens only its English name owns
/// (automatic, from the client language's text index; search over display name, id, names and tokens; row = display
/// name, token count, origin, conflict marker), New, Export for the repo (then the "drop own copies" question), the
/// ignored tokens and the generic names. A character row opens <see cref="NativeGameVoiceCharacterDetailWindow"/>; an
/// automatic row only acts through "Take over" (an own character carrying its names, checked to keep the same tokens). Every change is one
/// <see cref="IGameVoiceCharacterService.Apply"/> off the frame thread; <see cref="IGameVoiceCharacterService.Changed"/>
/// only sets a flag, the lists are rebuilt in <c>OnUpdate</c>. Text only: nothing here touches game audio.
/// </summary>
public sealed unsafe class NativeGameVoiceCharactersWindow : NativeAddon, E2eUi.IE2eSweepable
{
    private readonly IGameVoiceCharacterService _characters;
    private readonly IGameVoiceCharacterLookup _lookup;
    private readonly IClientState _clientState;
    private readonly ILogService _log;
    private readonly Configuration _config;
    private readonly Action<string> _openCharacter;
    private readonly TimeProvider _time;
    private readonly Action _onChanged;
    private readonly Action _onSpeakerMapsChanged;
    private readonly HashSet<string> _takingOver = new(StringComparer.Ordinal);

    private readonly GameVoiceRowList<GameVoiceRowNode1> _characterList = new();
    private readonly GameVoiceRowList<GameVoiceRowNode1> _ignoredList = new();
    private readonly GameVoiceRowList<GameVoiceRowNode1> _genericList = new();

    private TextInputNode? _searchInput;
    private TextNode? _statusLabel;
    private NativeConfirmWindow? _confirmWindow;

    private string _search = "";
    private string _newName = "";
    private string _newGenericName = "";
    private DateTimeOffset? _searchPendingSince;
    private string? _pendingSearch;
    private volatile bool _dirty = true;
    // Op and export results; empty = show the state of the automatic speakers instead.
    private volatile string _opStatus = "";
    private string? _shownStatus;
    private List<GameVoiceCharacterRow> _rows = new();
    private IReadOnlyList<GameVoiceAutomaticSpeaker> _automatic = Array.Empty<GameVoiceAutomaticSpeaker>();
    private volatile IReadOnlyList<GameVoiceAutomaticSpeaker>? _pendingAutomatic;
    private volatile bool _automaticDirty = true;
    private volatile bool _loading;
    private volatile bool _loadFailed;
    private bool? _loadedAvailable;
    private CancellationTokenSource? _loadCts;
    private volatile string? _pendingOpen;
    private volatile IReadOnlyList<string>? _pendingDropAsk;

    public NativeGameVoiceCharactersWindow(
        IGameVoiceCharacterService characters,
        IGameVoiceCharacterLookup lookup,
        IClientState clientState,
        ILogService log,
        Configuration config,
        Action<string> openCharacter,
        TimeProvider? timeProvider = null)
    {
        _characters = characters;
        _lookup = lookup;
        _clientState = clientState;
        _log = log;
        _config = config;
        _openCharacter = openCharacter;
        _time = timeProvider ?? TimeProvider.System;
        _onChanged = () => _dirty = true;
        _onSpeakerMapsChanged = () => _automaticDirty = true;
        // Subscribed for the window's lifetime: OnFinalize runs on every close.
        _characters.Changed += _onChanged;
        _lookup.SpeakerMapsChanged += _onSpeakerMapsChanged;
    }

    /// <summary>The "drop own copies?" popup while open, part of the dialogue-advance hit test.</summary>
    internal KamiToolKit.Core.Primitives.NativeAddon.NativeAddon? ConfirmWindow => _confirmWindow;

    /// <summary>
    /// E2E stage <c>ui</c>: the three lists and the detail of the first visible character (a view). The search field is a
    /// control; Export and opening a character by id are actions the stages own.
    /// </summary>
    E2eUi.E2eSweepSteps E2eUi.IE2eSweepable.SweepSteps() => new E2eUi.E2eSweepSteps()
        .List("characters", _characterList.ScrollView)
        .List("ignored-tokens", _ignoredList.ScrollView)
        .List("generic-names", _genericList.ScrollView)
        .Add(OpenFirstDetailStep, OpenFirstVisible)
        .Type("search", _searchInput)
        .Action(OwnedWindowActions.GameVoiceCharactersExport, Export)
        .Command(OwnedWindowActions.GameVoiceCharacterOpenPrefix, id => _openCharacter(id))
        .Command(OwnedWindowActions.GameVoiceCharacterTakeOverPrefix, owner =>
        {
            if (_automatic.FirstOrDefault(a => a.Owner == owner) is { } speaker) TakeOver(speaker);
        });

    internal const string OpenFirstDetailStep = "detail:characters:open-first";

    /// <summary>Opens the window searching for <paramref name="search"/> (NPC edit: show the conflicting characters).</summary>
    public void ShowSearch(string search)
    {
        _pendingSearch = search ?? "";
        if (!IsOpen) Open();
    }

    protected override void OnSetup(AtkUnitBase* addon, Span<AtkValue> atkValueSpan)
    {
        // The window object outlives a close, its nodes do not: the new inputs are empty, the new lists need rows.
        _search = "";
        _newName = "";
        _newGenericName = "";
        _searchPendingSince = null;
        _dirty = true;
        _automaticDirty = true;
        _opStatus = "";
        _shownStatus = null;

        var pos = ContentStartPosition;
        var size = ContentSize;
        var w = size.X;
        var y = pos.Y;

        var exportButton = Button(Loc.S("Export for the repo"), 160, Export);
        _searchInput = Input(Loc.S("Search name, id or token"), w - exportButton.Width - 8, 60, "", v =>
        {
            _search = v;
            _searchPendingSince = _time.GetUtcNow();
        });
        _searchInput.Position = new Vector2(pos.X, y);
        exportButton.Position = new Vector2(pos.X + w - exportButton.Width, y + 2);
        AddNode(_searchInput);
        AddNode(exportButton);
        y += 32;

        var createButton = Button(Loc.S("Create"), 100, CreateCharacter);
        var newInput = Input(Loc.S("Display name of a new game voice character"), w - createButton.Width - 8, 60, "", v => _newName = v);
        newInput.Position = new Vector2(pos.X, y);
        createButton.Position = new Vector2(pos.X + w - createButton.Width, y + 2);
        AddNode(newInput);
        AddNode(createButton);
        y += 34;

        const float statusH = 36f;
        const float lowerH = 200f;
        var characterH = pos.Y + size.Y - statusH - lowerH - 8 - y;
        AddNode(_characterList.Build(new Vector2(pos.X, y), new Vector2(w, characterH),
            new GameVoiceRowContext(OnCharacterAction, row => OpenRow(row)), Loc.S("No game voice characters found.")));
        y += characterH + 6;

        var half = (w - 8) / 2;
        var ignoredTitle = Label(Loc.S("Ignored tokens (nobody's game voice)"), half);
        ignoredTitle.AddTextFlags(TextFlags.Ellipsis);
        ignoredTitle.Position = new Vector2(pos.X, y);
        AddNode(ignoredTitle);
        var genericTitle = Label(Loc.S("Generic names (only usable as context names)"), half);
        genericTitle.AddTextFlags(TextFlags.Ellipsis);
        genericTitle.Position = new Vector2(pos.X + half + 8, y);
        AddNode(genericTitle);
        y += 20;

        var lowerListH = lowerH - 20 - 34;
        AddNode(_ignoredList.Build(new Vector2(pos.X, y), new Vector2(half, lowerH - 20),
            new GameVoiceRowContext(OnIgnoredAction), Loc.S("No ignored tokens.")));
        AddNode(_genericList.Build(new Vector2(pos.X + half + 8, y), new Vector2(half, lowerListH),
            new GameVoiceRowContext(OnGenericAction), Loc.S("No generic names.")));
        var addGenericButton = Button(Loc.S("Add"), 80, AddGenericName);
        var genericInput = Input(Loc.S("Generic name"), half - addGenericButton.Width - 8, 40, "", v => _newGenericName = v);
        genericInput.Position = new Vector2(pos.X + half + 8, y + lowerListH + 4);
        addGenericButton.Position = new Vector2(pos.X + w - addGenericButton.Width, y + lowerListH + 6);
        AddNode(genericInput);
        AddNode(addGenericButton);

        _statusLabel = Label("", w);
        _statusLabel.AddTextFlags(TextFlags.WordWrap | TextFlags.MultiLine);
        _statusLabel.Size = new Vector2(w, statusH);
        _statusLabel.Position = new Vector2(pos.X, pos.Y + size.Y - statusH);
        AddNode(_statusLabel);
    }

    protected override void OnUpdate(AtkUnitBase* addon)
    {
        ScreenClampHelper.ClampToScreen(addon, Size);

        if (_pendingSearch is { } search && _searchInput != null)
        {
            _pendingSearch = null;
            _searchInput.String = search;
            _search = search;
            _searchPendingSince = null;
            RebuildCharacters(toTop: true);
        }

        if (_automaticDirty || _loadedAvailable != _lookup.IsAvailable) StartAutomaticLoad();
        if (_pendingAutomatic is { } loaded)
        {
            _pendingAutomatic = null;
            _automatic = loaded;
            _dirty = true;
        }

        if (_dirty)
        {
            _dirty = false;
            RebuildCharacters(toTop: false);
            RebuildIgnoredAndGeneric();
        }
        else if (VcmTreeView.IsDue(_searchPendingSince, _time.GetUtcNow(), VcmTreeView.SearchDelay))
        {
            _searchPendingSince = null;
            RebuildCharacters(toTop: true);
        }

        var status = _opStatus.Length > 0 ? _opStatus : AutomaticStatus();
        if (_statusLabel != null && status != _shownStatus)
        {
            _shownStatus = status;
            _statusLabel.String = status;
        }

        if (_pendingOpen is { } id)
        {
            _pendingOpen = null;
            _openCharacter(id);
        }

        if (_pendingDropAsk is { } covered)
        {
            _pendingDropAsk = null;
            AskDropOwnCopies(covered);
        }

        _characterList.Hover();
        _ignoredList.Hover();
        _genericList.Hover();
    }

    private void RebuildCharacters(bool toTop)
    {
        var set = _characters.Current;
        _rows = GameVoiceCharacterListView.CharacterRows(set.Characters, _automatic, _search, set);
        _characterList.SetRows(_rows.Select(r => new GameVoiceListRow(r.Text, r.Detail, r.Button, Tag: r.Tag)).ToList(), toTop,
            Loc.S("No game voice characters found."));
    }

    private string AutomaticStatus() =>
        !_lookup.IsAvailable ? Loc.S(GameVoiceCharacterListView.OptInHint)
        : _loading ? Loc.S("Loading game-voice speakers...")
        : _loadFailed ? Loc.S("Game-voice speakers could not be loaded - see logs")
        : "";

    /// <summary>Automatic speakers off the frame thread; the opt-in off gives none (and the status says why).</summary>
    private void StartAutomaticLoad()
    {
        _automaticDirty = false;
        _loadCts?.Cancel();
        var available = _lookup.IsAvailable;
        _loadedAvailable = available;
        _loadFailed = false;
        if (!available)
        {
            _loading = false;
            _pendingAutomatic = Array.Empty<GameVoiceAutomaticSpeaker>();
            return;
        }
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var language = _clientState.ClientLanguage;
        _loading = true;
        Task.Run(() =>
        {
            try
            {
                var speakers = _lookup.GetAutomaticSpeakersAsync(language, cts.Token).GetAwaiter().GetResult();
                if (!cts.IsCancellationRequested) _pendingAutomatic = speakers;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _log.Warning(nameof(StartAutomaticLoad), ex.ToString(), new EKEventId(0, TextSource.None));
                _loadFailed = true;
            }
            finally
            {
                if (ReferenceEquals(_loadCts, cts)) _loading = false;
            }
        });
    }

    protected override void OnFinalize(AtkUnitBase* addon)
    {
        _loadCts?.Cancel();
        _loading = false;
    }

    /// <summary>
    /// "Take over": an own character carrying the speaker's names (and its rows' ids), kept only when it resolves the same
    /// tokens the speaker had; an existing character with the name opens instead (several: the search shows them).
    /// </summary>
    private void TakeOver(GameVoiceAutomaticSpeaker speaker)
    {
        lock (_takingOver)
            if (!_takingOver.Add(speaker.Owner)) return;
        var language = _clientState.ClientLanguage;
        Task.Run(() =>
        {
            try
            {
                var ids = _lookup.NpcIdsForName(speaker.EnglishName).ToHashSet();
                var ownIds = _lookup.SearchNpcs(speaker.EnglishName, ClientLanguage.English, 500)
                    .Where(r => ids.Contains(r.NpcId) && VoiceExtractKey.Normalize(r.EnglishName) == speaker.Owner)
                    .Select(r => r.NpcId).Distinct().OrderBy(i => i).ToList();
                var plan = GameVoiceCharacterListView.TakeOverPlan(speaker, _characters.Current, ownIds);
                switch (plan.Action)
                {
                    case GameVoiceNpcEditAction.Open:
                        _pendingOpen = plan.CharacterId;
                        return;
                    case GameVoiceNpcEditAction.ShowConflict:
                        _pendingSearch = plan.DisplayName;
                        return;
                    case GameVoiceNpcEditAction.Refused:
                        _opStatus = Loc.S("This name is generic and cannot be taken over.");
                        return;
                }
                var (id, error) = GameVoiceCharacterCreation.Apply(_characters, plan);
                _opStatus = GameVoiceCharacterListView.OpErrorText(error);
                if (id == null) return;
                var tokens = _lookup.TokensOfCharacterAsync(id, language, CancellationToken.None).GetAwaiter().GetResult();
                if (!tokens.OrderBy(t => t, StringComparer.Ordinal).SequenceEqual(speaker.Tokens.OrderBy(t => t, StringComparer.Ordinal)))
                {
                    _characters.Apply(GameVoiceCharacterOp.Delete(id));
                    _opStatus = Loc.S("The game voice changed while taking over: undone.");
                    return;
                }
                _pendingOpen = id;
            }
            catch (Exception ex)
            {
                _log.Error(nameof(TakeOver), ex.ToString(), new EKEventId(0, TextSource.None));
                _opStatus = Loc.S("Failed — see logs");
            }
            finally
            {
                lock (_takingOver) _takingOver.Remove(speaker.Owner);
            }
        });
    }

    private void RebuildIgnoredAndGeneric()
    {
        var set = _characters.Current;
        var remove = Loc.S("Remove");
        _ignoredList.SetRows(set.IgnoredTokens
            .OrderBy(t => t.Value, StringComparer.Ordinal)
            .Select(t => new GameVoiceListRow(t.Value, GameVoiceCharacterListView.ItemOriginText(t.Origin), remove, Tag: t.Value))
            .ToList(), toTop: false, Loc.S("No ignored tokens."));
        _genericList.SetRows(set.GenericNames
            .OrderBy(n => n.Value, StringComparer.OrdinalIgnoreCase)
            .Select(n => new GameVoiceListRow(n.Value, GameVoiceCharacterListView.ItemOriginText(n.Origin), remove, Tag: n.Value))
            .ToList(), toTop: false, Loc.S("No generic names."));
    }

    private void OnCharacterAction(GameVoiceListRow row, int _)
    {
        if (row.Tag is GameVoiceCharacterRowTag.Automatic automatic) TakeOver(automatic.Speaker);
        else OpenRow(row);
    }

    /// <summary>A click on the row text: opens a character; an automatic row has nothing to open.</summary>
    private void OpenRow(GameVoiceListRow row)
    {
        if (row.Tag is GameVoiceCharacterRowTag.Character character) _openCharacter(character.Id);
    }

    /// <summary>The first character row (never an automatic one: this step must not change anything).</summary>
    private void OpenFirstVisible()
    {
        if (GameVoiceCharacterListView.FirstCharacterRow(_rows) is { Tag: GameVoiceCharacterRowTag.Character character })
            _openCharacter(character.Id);
    }

    private void OnIgnoredAction(GameVoiceListRow row, int _)
    {
        if (row.Tag is string token) Apply(GameVoiceCharacterOp.UnignoreToken(token));
    }

    private void OnGenericAction(GameVoiceListRow row, int _)
    {
        if (row.Tag is string name) Apply(GameVoiceCharacterOp.RemoveGenericName(name));
    }

    private void AddGenericName() => Apply(GameVoiceCharacterOp.AddGenericName(_newGenericName));

    private void CreateCharacter() => Apply(GameVoiceCharacterOp.Create(_newName), openCreated: true);

    /// <summary>One op off the frame thread; a refusal shows its reason, a created character opens.</summary>
    private void Apply(GameVoiceCharacterOp op, bool openCreated = false)
    {
        Task.Run(() =>
        {
            try
            {
                var result = _characters.Apply(op);
                _opStatus = GameVoiceCharacterListView.OpErrorText(result.Error);
                if (openCreated && result.CreatedId is { } created) _pendingOpen = created;
            }
            catch (Exception ex)
            {
                _log.Error(nameof(NativeGameVoiceCharactersWindow), ex.ToString(), new EKEventId(0, TextSource.None));
                _opStatus = Loc.S("Failed — see logs");
            }
        });
    }

    /// <summary>Where "Export for the repo" writes (also used by Game Data Tools).</summary>
    internal static string RepoExportPath(Configuration config) =>
        System.IO.Path.Combine(GameVoiceReferenceService.HarvestDirectoryOf(config), GameVoiceReferenceService.CharacterRepoExportFile);

    internal static string ExportStatus(GameVoiceCharacterFile file, string path) =>
        string.Format(CultureInfo.InvariantCulture,
            Loc.S("{0} game voice character(s) written to {1}: copy it over Echokraut/Resources/GameVoiceCharacters.json and commit."),
            file.Characters.Count, path);

    private void Export()
    {
        var path = RepoExportPath(_config);
        Task.Run(() =>
        {
            try
            {
                var file = _characters.ExportForRepo(path);
                _opStatus = ExportStatus(file, path);
                var covered = _characters.OwnCharactersCoveredBy(file);
                if (covered.Count > 0) _pendingDropAsk = covered;
            }
            catch (Exception ex)
            {
                _log.Error(nameof(Export), ex.ToString(), new EKEventId(0, TextSource.None));
                _opStatus = Loc.S("Failed — see logs");
            }
        });
    }

    private void AskDropOwnCopies(IReadOnlyList<string> covered)
    {
        _confirmWindow?.Dispose();
        var title = Loc.S("Drop own copies?");
        _confirmWindow = new NativeConfirmWindow(
            new[]
            {
                title,
                string.Format(CultureInfo.InvariantCulture,
                    Loc.S("The export contains {0} own game voice character(s). Drop them only once the export is part of the base file (embedded or remote); until then they would be lost."),
                    covered.Count),
            },
            Loc.S("Drop own copies"), Loc.S("Keep"),
            () =>
            {
                foreach (var id in covered) Apply(GameVoiceCharacterOp.Delete(id));
            },
            () => { })
        {
            InternalName = "EKGameVoiceDropCopies",
            Title = title,
            Size = new Vector2(520, 300),
        };
        _confirmWindow.Open();
    }

    public override void Dispose()
    {
        try { _characters.Changed -= _onChanged; } catch { }
        try { _lookup.SpeakerMapsChanged -= _onSpeakerMapsChanged; } catch { }
        _loadCts?.Cancel();
        try { if (_confirmWindow?.IsOpen == true) _confirmWindow.Close(); } catch { }
        try { _confirmWindow?.Dispose(); } catch { }
        _confirmWindow = null;
        base.Dispose();
    }
}
