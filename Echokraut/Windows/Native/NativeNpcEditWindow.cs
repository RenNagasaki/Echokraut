using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Helper.Functional.GameVoice;
using Echokraut.Localization;
using Echokraut.Services;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Echotools.Logging.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

/// <summary>
/// Popup that lets the user override an NPC's (or player's) Race, Gender, Voice, Volume, and Mute
/// after the fact. Used from the Voice Clip Manager when auto-detected/Lodestone values are wrong
/// or when fine-tuning per-NPC. Also shows how the game-voice reference resolves the NPC and opens or
/// creates its game-voice character (no free-text override any more).
/// </summary>
public sealed unsafe class NativeNpcEditWindow : NativeAddon, E2eUi.IE2eSweepable
{
    private readonly NpcMapData _npc;
    private readonly INpcDataService _npcData;
    private readonly ILogService _log;
    private readonly Configuration _config;
    private readonly Action _onSaved;
    private readonly IDatabaseService _db;
    private readonly IGameVoiceCharacterService _characters;
    private readonly IGameVoiceCharacterLookup _lookup;
    private readonly Action<string> _openCharacter;
    private readonly Action<string> _showCharacters;
    private readonly Action _onCharactersChanged;

    // Game-voice line: resolved off the frame thread, shown in OnUpdate.
    private TextNode? _gameVoiceLabel;
    private TextButtonNode? _gameVoiceButton;
    private volatile GameVoiceSpeakerResolution? _resolution;
    private volatile GameVoiceNpcEditPlan? _plan;
    private volatile bool _resolveRequested = true;
    private volatile bool _resolveReady;
    private volatile bool _resolving;
    private volatile string? _gameVoiceStatus;
    private volatile string? _pendingOpen;

    // Dropdowns are promoted to fields so OnUpdate can dim them when live generation is
    // unavailable (None mode): Race/Gender/Voice only matter for backend voice routing,
    // so they're locked, while Volume + Enabled stay interactive — those still affect
    // playback of pre-existing audio files.
    private StringDropDownNode? _raceDropDown;
    private StringDropDownNode? _genderDropDown;

    // Pending values — StringDropDownNode crashes when its label is updated mid-OnOptionSelected,
    // so we capture pending values and apply them on Save click.
    private NpcRaces _pendingRace;
    private Genders _pendingGender;
    private string _pendingVoiceKey;
    private float _pendingVolume;
    private bool _pendingEnabled;

    // Voices filtered for this NPC's identity. Built once at OnSetup against the *original*
    // race/gender/bodyType — the user re-opens the window after a race/gender change to refresh.
    private List<EchokrautVoice> _selectableVoices = new();

    // Voice dropdown + state for live sync of code-driven voice changes (e.g. when
    // BackendService.EnsureFittingVoice auto-reassigns the NPC's voice while this window
    // is open). Without this, the dropdown stays stuck at the open-time value and Save
    // would silently overwrite the auto-assigned voice with the stale captured key.
    private StringDropDownNode? _voiceDropDown;
    private string _noVoiceLabel = string.Empty;
    private bool _userPickedVoice;
    private string _lastSyncedVoiceKey = string.Empty;

    public NativeNpcEditWindow(
        NpcMapData npc,
        INpcDataService npcData,
        ILogService log,
        Configuration config,
        Action onSaved,
        IDatabaseService db,
        IGameVoiceCharacterService characters,
        IGameVoiceCharacterLookup lookup,
        Action<string> openCharacter,
        Action<string> showCharacters)
    {
        _npc = npc ?? throw new ArgumentNullException(nameof(npc));
        _npcData = npcData ?? throw new ArgumentNullException(nameof(npcData));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _onSaved = onSaved ?? throw new ArgumentNullException(nameof(onSaved));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _characters = characters ?? throw new ArgumentNullException(nameof(characters));
        _lookup = lookup ?? throw new ArgumentNullException(nameof(lookup));
        _openCharacter = openCharacter ?? throw new ArgumentNullException(nameof(openCharacter));
        _showCharacters = showCharacters ?? throw new ArgumentNullException(nameof(showCharacters));
        _onCharactersChanged = () => _resolveRequested = true;
        _characters.Changed += _onCharactersChanged;

        // Effective*, so reopening the window shows the correction the user made last time rather
        // than snapping back to what the game reports.
        _pendingRace = _npc.EffectiveRace;
        _pendingGender = _npc.EffectiveGender;
        _pendingVoiceKey = _npc.voice ?? "";
        _pendingVolume = _npc.Volume;
        _pendingEnabled = _npc.IsEnabled;
    }

    protected override void OnSetup(AtkUnitBase* addon, Span<AtkValue> atkValueSpan)
    {
        var pos = ContentStartPosition;
        var size = ContentSize;
        var w = size.X;

        // Layout offsets (relative to pos.Y). NPC name is shown in the window title.
        var y = 0f;

        // ── Race dropdown ────────────────────────────────────────────
        AddNode(new TextNode
        {
            Position = new Vector2(pos.X, pos.Y + y),
            Size = new Vector2(w, 18),
            String = Loc.S("Race"),
            FontType = FontType.Axis,
            FontSize = 13,
            TextColor = LabelColor,
        });
        y += 20;

        _raceDropDown = new StringDropDownNode
        {
            Position = new Vector2(pos.X, pos.Y + y),
            Size = new Vector2(w, 26),
            Options = [],
        };
        _raceDropDown.Options = new List<string>(Constants.RACENAMESLIST);
        var currentRaceName = _npc.EffectiveRace.ToString();
        _raceDropDown.SelectedOption = currentRaceName;
        if (_raceDropDown.LabelNode.Node != null)
            _raceDropDown.LabelNode.String = currentRaceName;
        _raceDropDown.OnOptionSelected = option =>
        {
            if (Enum.TryParse<NpcRaces>(option, out var race))
                _pendingRace = race;
        };
        AddNode(_raceDropDown);
        y += 36;

        // ── Gender dropdown ──────────────────────────────────────────
        AddNode(new TextNode
        {
            Position = new Vector2(pos.X, pos.Y + y),
            Size = new Vector2(w, 18),
            String = Loc.S("Gender"),
            FontType = FontType.Axis,
            FontSize = 13,
            TextColor = LabelColor,
        });
        y += 20;

        _genderDropDown = new StringDropDownNode
        {
            Position = new Vector2(pos.X, pos.Y + y),
            Size = new Vector2(w, 26),
            Options = [],
        };
        _genderDropDown.Options = new List<string>(Constants.GENDERNAMESLIST);
        var currentGenderName = _npc.EffectiveGender.ToString();
        _genderDropDown.SelectedOption = currentGenderName;
        if (_genderDropDown.LabelNode.Node != null)
            _genderDropDown.LabelNode.String = currentGenderName;
        _genderDropDown.OnOptionSelected = option =>
        {
            if (Enum.TryParse<Genders>(option, out var gender))
                _pendingGender = gender;
        };
        AddNode(_genderDropDown);
        y += 36;

        // ── Voice dropdown ───────────────────────────────────────────
        AddNode(new TextNode
        {
            Position = new Vector2(pos.X, pos.Y + y),
            Size = new Vector2(w, 18),
            String = Loc.S("Voice"),
            FontType = FontType.Axis,
            FontSize = 13,
            TextColor = LabelColor,
        });
        y += 20;

        // Always pull fresh from the service — _npc.Voices is set once at first encounter and
        // can go stale after a DB wipe + repopulate or when EnsureFittingVoice picks a voice
        // that wasn't loaded into _npc.Voices at the time the NPC was cached. Falling back on
        // the stale cache used to leave the assigned voice missing from the dropdown.
        var allVoices = _npcData.GetEchokrautVoices();
        _selectableVoices = allVoices
            .FindAll(v => v.IsSelectable(_npc.Name, _npc.EffectiveGender, _npc.EffectiveRace, _npc.BodyType));

        // Always include the currently-assigned voice even if it's no longer "selectable" by filter,
        // so the user can see what's set without losing it on accidental save.
        if (!string.IsNullOrEmpty(_npc.voice) && !_selectableVoices.Any(v => v.BackendVoice == _npc.voice))
        {
            var current = allVoices.Find(v => v.BackendVoice == _npc.voice);
            if (current != null) _selectableVoices.Add(current);
        }

        // Sort alphabetically (A→Z, case-insensitive) so the dropdown is easy to scan.
        _selectableVoices = _selectableVoices
            .OrderBy(v => v.VoiceName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Build option list. Empty option = "no voice" (lets user clear assignment).
        // The same localized string is used for display AND comparison, so option matching
        // still works across languages.
        _noVoiceLabel = Loc.S("(none)");
        var voiceOptions = new List<string> { _noVoiceLabel };
        voiceOptions.AddRange(_selectableVoices.Select(v => v.VoiceName));

        _voiceDropDown = new StringDropDownNode
        {
            Position = new Vector2(pos.X, pos.Y + y),
            Size = new Vector2(w, 26),
            Options = [],
        };
        _voiceDropDown.Options = voiceOptions;
        var currentVoiceLabel = string.IsNullOrEmpty(_npc.voice)
            ? _noVoiceLabel
            : _selectableVoices.Find(v => v.BackendVoice == _npc.voice)?.VoiceName ?? _noVoiceLabel;
        _voiceDropDown.SelectedOption = currentVoiceLabel;
        if (_voiceDropDown.LabelNode.Node != null)
            _voiceDropDown.LabelNode.String = currentVoiceLabel;
        _lastSyncedVoiceKey = _npc.voice ?? "";
        _voiceDropDown.OnOptionSelected = option =>
        {
            _userPickedVoice = true;
            if (option == _noVoiceLabel)
            {
                _pendingVoiceKey = "";
                return;
            }
            var match = _selectableVoices.Find(v => v.VoiceName == option);
            if (match != null) _pendingVoiceKey = match.BackendVoice;
        };
        AddNode(_voiceDropDown);
        y += 36;

        // ── Volume slider ────────────────────────────────────────────
        AddNode(new TextNode
        {
            Position = new Vector2(pos.X, pos.Y + y),
            Size = new Vector2(w, 18),
            String = Loc.S("Volume"),
            FontType = FontType.Axis,
            FontSize = 13,
            TextColor = LabelColor,
        });
        y += 20;

        var volSlider = _volumeSlider = new SliderNode
        {
            Position = new Vector2(pos.X, pos.Y + y),
            Size = new Vector2(w, 20),
            Range = 0..200,
            Value = (int)(_npc.Volume * 100),
        };
        volSlider.OnValueUpdate = v => _pendingVolume = v / 100.0f;
        AddNode(volSlider);
        y += 28;

        // ── Enabled checkbox ─────────────────────────────────────────
        // Whole-character toggle (CharacterContext.IsEnabled). Distinct from the
        // per-instance mute in DialogExtraOptions which only silences this NPC's specific
        // ENpcBase ID (CharacterInstance.IsMuted).
        var enabledCheck = WithLabelColor(new CheckboxNode
        {
            Position = new Vector2(pos.X, pos.Y + y),
            Size = new Vector2(w, 24),
            String = Loc.S("Enabled"),
            IsChecked = _npc.IsEnabled,
            OnChecked = v => _pendingEnabled = v,
        });
        AddNode(enabledCheck);
        y += 32;

        // ── Game voice: how the reference resolves this NPC + its game-voice character ─────
        _gameVoiceLabel = Label(GameVoiceCharacterListView.ResolutionText(null, _characters.Current), w);
        _gameVoiceLabel.AddTextFlags(TextFlags.WordWrap | TextFlags.MultiLine);
        _gameVoiceLabel.Size = new Vector2(w, 36);
        _gameVoiceLabel.Position = new Vector2(pos.X, pos.Y + y);
        AddNode(_gameVoiceLabel);
        y += 38;
        _gameVoiceButton = new TextButtonNode
        {
            Position = new Vector2(pos.X, pos.Y + y),
            Size = new Vector2(w, 28),
            String = GameVoiceCharacterListView.NpcEditButtonText(null),
            OnClick = OnGameVoiceButton,
        };
        AddNode(_gameVoiceButton);
        y += 36;
        // A reopen builds new nodes: show the last result again.
        _resolveReady = _resolution != null;

        // ── Save / Cancel ────────────────────────────────────────────
        var saveBtn = new TextButtonNode
        {
            Position = new Vector2(pos.X, pos.Y + y),
            Size = new Vector2(w / 2 - 4, 28),
            String = Loc.S("Save"),
        };
        saveBtn.OnClick = SaveClicked;
        AddNode(saveBtn);

        var cancelBtn = new TextButtonNode
        {
            Position = new Vector2(pos.X + w / 2 + 4, pos.Y + y),
            Size = new Vector2(w / 2 - 4, 28),
            String = Loc.S("Cancel"),
        };
        cancelBtn.OnClick = Close;
        AddNode(cancelBtn);
    }

    protected override void OnUpdate(AtkUnitBase* addon)
    {
        UpdateGameVoice();

        // Race / Gender / Voice are pure backend-routing config — they have nothing to do
        // with playback of pre-existing audio. Lock them in None mode (Volume + Enabled stay
        // interactive). Cheap to set Alpha each frame; no transition tracking needed.
        var liveGen = _config.HasLiveGeneration;
        Dim(_raceDropDown, liveGen);
        Dim(_genderDropDown, liveGen);
        Dim(_voiceDropDown, liveGen);

        if (_voiceDropDown is null) return;

        // Pick up code-driven voice changes (e.g. BackendService.EnsureFittingVoice
        // auto-reassignment) while the window is open. Only sync if the user hasn't
        // manually picked something — once they do, their choice owns the dropdown.
        var live = _npc.voice ?? "";
        if (_userPickedVoice || live == _lastSyncedVoiceKey) return;

        _lastSyncedVoiceKey = live;
        _pendingVoiceKey = live;

        // If the new voice isn't in our cached _selectableVoices (race/gender filter
        // mismatch, or DB voice list grew since OnSetup), pull it in dynamically and
        // rebuild the option list so the dropdown can display the actual selection.
        if (!string.IsNullOrEmpty(live) && !_selectableVoices.Any(v => v.BackendVoice == live))
        {
            var match = _npcData.GetEchokrautVoices().Find(v => v.BackendVoice == live);
            if (match != null)
            {
                _selectableVoices.Add(match);
                var newOptions = new List<string> { _noVoiceLabel };
                newOptions.AddRange(_selectableVoices.Select(v => v.VoiceName));
                _voiceDropDown.Options = newOptions;
            }
        }

        var newLabel = string.IsNullOrEmpty(live)
            ? _noVoiceLabel
            : _selectableVoices.Find(v => v.BackendVoice == live)?.VoiceName ?? live;
        _voiceDropDown.SelectedOption = newLabel;
        if (_voiceDropDown.LabelNode.Node != null)
            _voiceDropDown.LabelNode.String = newLabel;
    }


    /// <summary>Log form of an optional override: "none" reads better than an empty string.</summary>
    private static string Describe<T>(T? value) where T : struct => value.HasValue ? value.Value.ToString()! : "none";

    private SliderNode? _volumeSlider;

    /// <summary>
    /// E2E (stage <c>game-voice</c>, part <c>npc-edit</c>, plan › C3): every field waits for Save, so picks and the slider
    /// are controls; Save, Cancel and the game-voice button are actions the stage owns. Nothing here is swept.
    /// </summary>
    E2eUi.E2eSweepSteps E2eUi.IE2eSweepable.SweepSteps() => new E2eUi.E2eSweepSteps()
        .Pick("race", _raceDropDown)
        .Pick("gender", _genderDropDown)
        .Pick("voice", _voiceDropDown)
        .Slide("volume", _volumeSlider)
        .Action(OwnedWindowActions.NpcEditSave, SaveClicked)
        .Action(OwnedWindowActions.NpcEditCancel, Close)
        .Action(OwnedWindowActions.NpcEditGameVoice, OnGameVoiceButton);

    // ── Game voice ───────────────────────────────────────────────────────────

    private void UpdateGameVoice()
    {
        if (_resolveRequested && !_resolving)
        {
            _resolveRequested = false;
            StartResolve();
        }
        if (_resolveReady && _gameVoiceLabel != null && _gameVoiceButton != null)
        {
            _resolveReady = false;
            _gameVoiceLabel.String = GameVoiceCharacterListView.ResolutionText(_resolution, _characters.Current);
            _gameVoiceButton.String = GameVoiceCharacterListView.NpcEditButtonText(_plan);
        }
        if (_gameVoiceStatus is { } status && _gameVoiceLabel != null)
        {
            _gameVoiceStatus = null;
            _gameVoiceLabel.String = status;
        }
        if (_pendingOpen is { } id)
        {
            _pendingOpen = null;
            _openCharacter(id);
        }
    }

    /// <summary>
    /// Resolves the NPC like a spoken line without text would be (DB character + its instance ids) and plans the
    /// button. DB and lookup calls only, off the frame thread; nothing reads game audio.
    /// </summary>
    private void StartResolve()
    {
        _resolving = true;
        var name = _npc.Name;
        var language = _npc.Language;
        Task.Run(() =>
        {
            try
            {
                var character = _db.FindCharacter(name, _npc.Gender, _npc.Race, (int)language);
                var characterId = character?.Id ?? 0;
                var instanceIds = characterId > 0
                    ? _db.GetInstancesForCharacter(characterId).Where(i => i.NpcBaseId > 0).Select(i => (uint)i.NpcBaseId).ToList()
                    : new List<uint>();
                // GetResult, not await: C# forbids await in this unsafe class; this runs on a pool thread.
                var resolution = _lookup.ResolveAsync(new GameVoiceSpeaker(characterId, name, 0, language), default).GetAwaiter().GetResult();
                var rows = instanceIds.Count > 0 ? _lookup.SearchNpcs(name, language, 500) : Array.Empty<GameVoiceNpcInfo>();
                var uniqueIds = GameVoiceCharacterListView.UniqueEnglishNameIds(instanceIds, rows);
                _plan = GameVoiceCharacterListView.PlanNpcEdit(name, GameVoiceCharacterResolver.LanguageCode(language), resolution,
                    _characters.Current, uniqueIds, _lookup.LastLineContext(language));
                _resolution = resolution;
                _resolveReady = true;
            }
            catch (Exception ex)
            {
                _log.Warning(nameof(StartResolve), ex.Message, new EKEventId(0, TextSource.None));
            }
            finally
            {
                _resolving = false;
            }
        });
    }

    private void OnGameVoiceButton()
    {
        if (_plan is not { } plan) return;
        switch (plan.Action)
        {
            case GameVoiceNpcEditAction.Open when plan.CharacterId != null:
                _openCharacter(plan.CharacterId);
                break;
            case GameVoiceNpcEditAction.ShowConflict:
                _showCharacters(_npc.Name);
                break;
            case GameVoiceNpcEditAction.Create:
                CreateCharacter(plan);
                break;
        }
    }

    /// <summary>Create + the plan's ops, one after another off the frame thread; the new character opens.</summary>
    private void CreateCharacter(GameVoiceNpcEditPlan plan)
    {
        _plan = null;
        Task.Run(() =>
        {
            try
            {
                var (id, error) = GameVoiceCharacterCreation.Apply(_characters, plan);
                if (error != GameVoiceCharacterOpError.None) _gameVoiceStatus = GameVoiceCharacterListView.OpErrorText(error);
                if (id != null) _pendingOpen = id;
            }
            catch (Exception ex)
            {
                _log.Error(nameof(CreateCharacter), ex.ToString(), new EKEventId(0, TextSource.None));
                _gameVoiceStatus = Loc.S("Failed — see logs");
            }
            finally
            {
                _resolveRequested = true;
            }
        });
    }

    public override void Dispose()
    {
        try { _characters.Changed -= _onCharactersChanged; } catch { }
        base.Dispose();
    }

    private void SaveClicked()
    {
        try
        {
            // A correction is stored only where it actually differs from what the GAME reports;
            // picking the game's own value back means "no correction", not "correction to the same
            // thing", so the override is dropped and the entry stops being marked as edited.
            var genderOverride = _pendingGender != _npc.Gender ? _pendingGender : (Genders?)null;
            var raceOverride = _pendingRace != _npc.Race ? _pendingRace : (NpcRaces?)null;

            var overrideChanged = genderOverride != _npc.GenderOverride || raceOverride != _npc.RaceOverride;
            var anyChange = overrideChanged
                || _pendingVoiceKey != (_npc.voice ?? "")
                || Math.Abs(_pendingVolume - _npc.Volume) > 0.001f
                || _pendingEnabled != _npc.IsEnabled;

            if (!anyChange)
            {
                Close();
                return;
            }

            // Name, Gender and Race are NOT touched: they are the lookup key and are re-derived from
            // the game on every line. Writing the user's opinion into them orphans the row and the
            // next spoken line recreates the original — the duplicate this window used to produce.
            _npc.voice = _pendingVoiceKey;
            _npc.Volume = _pendingVolume;
            _npc.IsEnabled = _pendingEnabled;

            _npcData.SaveCharacterWithIdentityOverride(_npc, genderOverride, raceOverride);

            _log.Info(nameof(NativeNpcEditWindow),
                $"Updated character {_npc.Name} (game: {_npc.Gender}/{_npc.Race}): " +
                $"GenderOverride={Describe(genderOverride)}, RaceOverride={Describe(raceOverride)}, " +
                $"Voice='{_pendingVoiceKey}', Volume={_pendingVolume:0.00}, Enabled={_pendingEnabled}",
                new EKEventId(0, TextSource.None));

            _onSaved();
            Close();
        }
        catch (Exception ex)
        {
            _log.Warning(nameof(NativeNpcEditWindow),
                $"Failed to save character edit: {ex.Message}",
                new EKEventId(0, TextSource.None));
        }
    }
}
