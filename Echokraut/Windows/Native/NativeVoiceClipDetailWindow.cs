using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Echokraut.DataClasses;
using Echokraut.DataClasses.Database;
using Echotools.UI;
using Echotools.UI.Nodes;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Echokraut.Localization;
using Echokraut.Services;
using Echotools.Logging.Enums;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit;
using KamiToolKit.Core.Enums;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;
using KamiToolKit.UI.Nodes.Layout;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

public sealed unsafe class NativeVoiceClipDetailWindow : NativeAddon, E2eUi.IE2eSweepable
{
    private readonly IDatabaseService _db;
    private readonly IVoiceClipManagerService _voiceClipManager;
    private readonly IAudioPlaybackService _audioPlayback;
    private readonly Configuration _config;
    // Opens the shared full-text popup (NativeTextViewWindow); framework thread only.
    private readonly Action<string, string> _showFullText;

    private TextButtonNode? _genToggleButton;
    private StatusProgressBar? _progressBar;
    private int _genDone;
    private int _genTotal;
    private CancellationTokenSource? _genCts;
    private bool _genRunning;
    // Written from generation continuations, shown by the throttled progress-bar update.
    private volatile string? _resultText;

    private ListNode<VoiceClipEntity, VoiceClipDetailRowNode>? _clipList;
    private readonly RecycledListScrollView<VoiceClipEntity, VoiceClipDetailRowNode> _clipListView;
    private bool _collisionListStale;

    /// <summary>
    /// E2E stage <c>ui</c>: the clip list (scroll to end/start) and the full text of the first visible clip.
    /// Play/generate/delete stay out: they act.
    /// </summary>
    E2eUi.E2eSweepSteps E2eUi.IE2eSweepable.SweepSteps() => new E2eUi.E2eSweepSteps()
        .List("clips", _clipListView)
        .Add("text:clips:open-first", OpenFirstVisibleText);

    // Replaced, never mutated: event handlers on other threads assign a new list.
    private volatile List<VoiceClipEntity> _voiceClips = new();
    private HashSet<int>? _voiceClipIdFilter; // IDs from original filtered set
    private int _characterId;
    private volatile bool _needsRebuild;
    private bool _clipsNewGroup;
    // Per-NPC "Edit Character" action supplied by the manager window (it owns the edit popup).
    // Null when opened without an editable character; the button is a no-op in that case.
    private Action? _onEditCharacter;

    private int? _playingVoiceClipId;
    // Filled off the frame thread (IsGameVoiceClip is a DB query); rows only read it. Missing = not known yet.
    private readonly ConcurrentDictionary<int, (bool HasAudio, bool IsGameVoice)> _clipState = new();
    private Action? _pendingAction; // Deferred click action to avoid ATK use-after-free
    private int _progressUpdateCounter;

    // ── Saved-count cache for the progress bar ──
    // Computing the saved count means hitting the DB + filesystem once per clip; with large
    // categories (2000+ clips) doing that synchronously every 30 frames drops FPS noticeably.
    // Recompute on a background task whenever the underlying data changes (VoiceClipUpdated,
    // VoiceClipLogged, dataset swap, generate-all batch step) and read cached values from
    // OnUpdate. The dirty flag forces a refresh on the next tick.
    private volatile int _cachedSavedCount;
    private volatile int _cachedTotalCount;
    private volatile bool _savedCountDirty = true;
    private volatile bool _savedCountCalcRunning;

    private readonly Action _onVoiceClipUpdated;
    private readonly Action _onVoiceClipLogged;
    private readonly Action<Echokraut.DataClasses.VoiceMessage?> _onCurrentMessageChanged;

    public NativeVoiceClipDetailWindow(
        IDatabaseService db,
        IVoiceClipManagerService voiceClipManager,
        IAudioPlaybackService audioPlayback,
        Configuration config,
        Action<string, string> showFullText)
    {
        _db = db;
        _voiceClipManager = voiceClipManager;
        _audioPlayback = audioPlayback;
        _config = config;
        _showFullText = showFullText;
        _clipListView = new RecycledListScrollView<VoiceClipEntity, VoiceClipDetailRowNode>(() => _clipList);

        _onVoiceClipUpdated = () => _savedCountDirty = true;
        _onVoiceClipLogged = () =>
        {
            if (_characterId > 0 && IsOpen)
            {
                ReloadFilteredVoiceClips();
                _needsRebuild = true;
                _savedCountDirty = true;
            }
        };
        _onCurrentMessageChanged = msg =>
        {
            if (msg == null) _playingVoiceClipId = null;
        };
        // Subscribed for the window's lifetime: OnFinalize runs on every close.
        _voiceClipManager.VoiceClipUpdated += _onVoiceClipUpdated;
        _db.VoiceClipLogged += _onVoiceClipLogged;
        _audioPlayback.CurrentMessageChanged += _onCurrentMessageChanged;
    }

    protected override void OnSetup(AtkUnitBase* addon, Span<AtkValue> atkValueSpan)
    {
        // Shift content up to remove empty tab bar space
        ContentPadding = new Vector2(8.0f, -20.0f);
        var pos = ContentStartPosition;
        var size = ContentSize;

        // Action buttons row (offset from content top to avoid overlapping window title)
        var btnY = pos.Y + 24;
        var btnRow = new HorizontalListNode
        {
            Position = new Vector2(pos.X, btnY),
            Size = new Vector2(size.X, 26),
            ItemSpacing = 4,
        };
        _genToggleButton = Button(Loc.S("Generate All Unsaved"), 160, () =>
        {
            if (_genRunning)
            {
                _genCts?.Cancel();
                return;
            }

            _genRunning = true;
            _genCts?.Dispose();
            _genCts = new CancellationTokenSource();
            if (_genToggleButton != null) _genToggleButton.String = Loc.S("Stop");
            _genDone = 0;
            _genTotal = 0;
            _resultText = null;
            ShowProgressBar(true);

            _voiceClipManager.GenerateAllUnsaved(_voiceClips,
                (done, total) =>
                {
                    _genDone = done;
                    _genTotal = total;
                    _savedCountDirty = true;
                },
                _genCts.Token).ContinueWith(t =>
            {
                _resultText = t.IsCompletedSuccessfully ? VoiceClipGenerationText.Summary(t.Result) : null;
                _genRunning = false;
                if (_genToggleButton != null) _genToggleButton.String = Loc.S("Generate All Unsaved");
                ShowProgressBar(false);
                _savedCountDirty = true;
            });
        });
        btnRow.AddNode(_genToggleButton);

        // Delete all locally saved audio for the currently shown group.
        btnRow.AddNode(Button(Loc.S("Delete All Saved"), 140, () =>
        {
            if (_voiceClipManager.IsGenerating) return;
            // Defer to next frame: deleting changes every row's state while the click is on the engine stack.
            _pendingAction = () =>
            {
                _audioPlayback.ClearQueue(TextSource.VoiceTest);
                var clips = _voiceClips;
                _voiceClipManager.DeleteAllSaved(clips);
                foreach (var vc in clips)
                    _clipState[vc.Id] = (false, false);
                _savedCountDirty = true;
            };
        }));

        // Edit the underlying character (Race/Gender/Voice). The manager window owns the edit
        // popup and supplies the callback via ShowVoiceClips; a no-op when none was provided.
        btnRow.AddNode(Button(Loc.S("Edit Character"), 130, () => _onEditCharacter?.Invoke()));

        AddNode(btnRow);

        // Progress bar on its own row below the action buttons (kept off the button row so
        // localized button widths can never overlap it).
        var progRowY = btnY + 30;
        _progressBar = new StatusProgressBar
        {
            Position = new Vector2(pos.X, progRowY),
            Size = new Vector2(size.X - 34, 28),
        };
        AddNode(_progressBar);

        // Measure widest source name (only sources that actually appear in encounters)
        var measureTxt = new TextNode { FontType = FontType.Axis, FontSize = 12 };
        var sourceNames = new[] { "AddonTalk", "AddonBattleTalk", "AddonBubble", "Chat" };
        var sourceWidth = 70f;
        foreach (var s in sourceNames)
        {
            var sw = measureTxt.GetTextDrawSize(s).X + 8;
            if (sw > sourceWidth) sourceWidth = sw;
        }
        measureTxt.Dispose();
        VoiceClipDetailRowNode.SourceWidth = sourceWidth;

        // ListNode rows are Width - 16 wide (scrollbar 8 + gap 8); the header columns match them.
        var rowW = size.X - 16;

        // Column headers (below the action-button row + the progress-bar row)
        var headerY = progRowY + 30;
        var headers = new HorizontalListNode
        {
            Position = new Vector2(pos.X, headerY),
            Size = new Vector2(rowW, 20),
            ItemSpacing = VoiceClipDetailRowNode.Gap,
        };
        headers.AddNode(Spacer(VoiceClipDetailRowNode.PlayColumnWidth, 20));
        headers.AddNode(HeaderLabel(Loc.S("Source"), sourceWidth));
        headers.AddNode(HeaderLabel(Loc.S("Timestamp"), VoiceClipDetailRowNode.TimestampWidth));
        headers.AddNode(HeaderLabel(Loc.S("Text"), VoiceClipDetailRowNode.TextWidth(rowW)));
        AddNode(headers);

        var sepY = headerY + 20;
        var sep = new HorizontalLineNode
        {
            Position = new Vector2(pos.X, sepY),
            Size = new Vector2(size.X, 4),
        };
        AddNode(sep);

        // ContentPadding.Y is negative to shift content up, which inflates ContentSize.Y.
        // Compensate so the list stays inside the window bottom border.
        var bottomOffset = Math.Abs(ContentPadding.Y);
        var listY = sepY + 6;
        var listH = pos.Y + size.Y - bottomOffset - 4 - listY;

        // Everything before Size: setting Size creates the rows, which take EnableSelection and
        // NodeReferenceData at creation.
        _clipList = new ListNode<VoiceClipEntity, VoiceClipDetailRowNode>
        {
            EnableSelection = false,
            AutoResetScroll = false,
            ItemSpacing = 0,
            NodeReferenceData = RowContext(),
            PlaceholderStringTextId = 0,
            PlaceholderString = Loc.S("No voice clips found."),
            Size = new Vector2(size.X, listH),
            Position = new Vector2(pos.X, listY),
        };
        AddNode(_clipList);

        // OnSetup runs again on every re-open; the clips stored by ShowVoiceClips go into the new list.
        if (_voiceClips.Count > 0)
            _needsRebuild = true;
    }

    private VoiceClipDetailRowContext RowContext() => new(
        PlayClip,
        GenerateClip,
        vc => _showFullText(Title.ToString(), vc.OriginalText),
        vc => ClipState(vc).HasAudio,
        vc => ClipState(vc).IsGameVoice,
        () => _playingVoiceClipId,
        () => _config.HasLiveGeneration,
        () => _voiceClipManager.IsGenerating,
        Loc.S("Game voice"));

    protected override void OnUpdate(AtkUnitBase* addon)
    {
        ScreenClampHelper.ClampToScreen(addon, Size);

        // Process deferred actions (button clicks that would cause use-after-free if run immediately)
        if (_pendingAction != null)
        {
            var action = _pendingAction;
            _pendingAction = null;
            action();
            return;
        }

        if (_needsRebuild && _clipList != null)
        {
            _needsRebuild = false;
            // Read before Options: after a shrink no row is visible any more and this would be -1.
            var first = _clipListView.FirstVisible;
            _clipList.Options = _voiceClips;
            // The Options setter does not refresh collision; ScrollTo runs the list's own scroll handler, which does.
            _clipListView.ScrollTo(_clipsNewGroup || first < 0 ? 0 : first);
            _clipsNewGroup = false;
            UpdateProgressBar();
        }

        _progressUpdateCounter++;
        if (_progressUpdateCounter >= 30)
        {
            _progressUpdateCounter = 0;
            UpdateProgressBar();
            // Dimmed but not removed, so users can still see the batch operation exists.
            NodeState.SetEnabled(_genToggleButton, _config.HasLiveGeneration);
        }

        if (_clipList != null)
        {
            foreach (var row in _clipList.OptionNodes)
                if (row.IsVisible && row.ApplyState())
                    _collisionListStale = true;
        }

        if (_collisionListStale)
        {
            _collisionListStale = false;
            addon->UpdateCollisionNodeList(false);
        }

        RecycledListHover.Update(_clipList);
    }

    private void PlayClip(VoiceClipEntity vc)
    {
        _pendingAction = () =>
        {
            if (_playingVoiceClipId == vc.Id)
            {
                _voiceClipManager.StopPlayback();
                _playingVoiceClipId = null;
                return;
            }

            var hasAudio = _voiceClipManager.HasLocalAudio(vc);
            // Block generation while batch is running (playback still allowed)
            if (!hasAudio && (_voiceClipManager.IsGenerating || !_config.HasLiveGeneration))
                return;

            _playingVoiceClipId = vc.Id;
            if (hasAudio)
            {
                _voiceClipManager.PlayVoiceClip(vc);
                return;
            }

            _resultText = null;
            _voiceClipManager.GenerateForVoiceClip(vc).ContinueWith(t =>
            {
                var result = t.IsCompletedSuccessfully ? t.Result : VoiceClipGenerationResult.BackendFailed;
                _resultText = VoiceClipGenerationText.Single(result, vc.Character?.Name ?? "");
                if (result == VoiceClipGenerationResult.Generated)
                    _voiceClipManager.PlayVoiceClip(vc);
                else
                    _playingVoiceClipId = null;
                ProbeClip(vc);
                _savedCountDirty = true;
            });
        };
    }

    private void GenerateClip(VoiceClipEntity vc)
    {
        if (_voiceClipManager.IsGenerating || !_config.HasLiveGeneration) return;
        // Defer to next frame to avoid ATK use-after-free
        _pendingAction = () =>
        {
            _audioPlayback.ClearQueue(TextSource.VoiceTest);
            _playingVoiceClipId = null;
            if (_voiceClipManager.HasLocalAudio(vc))
                _voiceClipManager.DeleteAudioForVoiceClip(vc);
            _clipState[vc.Id] = (false, false);
            _resultText = null;
            _voiceClipManager.GenerateForVoiceClip(vc).ContinueWith(t =>
            {
                var result = t.IsCompletedSuccessfully ? t.Result : VoiceClipGenerationResult.BackendFailed;
                _resultText = VoiceClipGenerationText.Single(result, vc.Character?.Name ?? "");
                ProbeClip(vc);
                _savedCountDirty = true;
            });
        };
    }

    private void OpenFirstVisibleText()
    {
        var index = _clipListView.FirstVisible;
        var options = _clipList?.Options;
        if (options == null || index < 0 || index >= options.Count) return;
        _showFullText(Title.ToString(), options[index].OriginalText);
    }

    private (bool HasAudio, bool IsGameVoice) ClipState(VoiceClipEntity vc)
        => _clipState.TryGetValue(vc.Id, out var state) ? state : (false, false);

    /// <summary>Off the frame thread only: reads the file system and the DB.</summary>
    private (bool HasAudio, bool IsGameVoice) ProbeClip(VoiceClipEntity vc)
    {
        var hasAudio = _voiceClipManager.HasLocalAudio(vc);
        // The game-voice mark only changes with the audio, so a known clip keeps it.
        var isGameVoice = hasAudio
                          && (_clipState.TryGetValue(vc.Id, out var known) && known.HasAudio
                              ? known.IsGameVoice
                              : _voiceClipManager.IsGameVoiceClip(vc));
        var state = (hasAudio, isGameVoice);
        _clipState[vc.Id] = state;
        return state;
    }

    private void ReloadFilteredVoiceClips()
    {
        var all = _db.GetVoiceClipsForCharacter(_characterId, 10000);
        if (_voiceClipIdFilter != null)
            all = all.FindAll(vc => _voiceClipIdFilter.Contains(vc.Id));
        _voiceClips = all
            .OrderBy(vc => vc.TextSource)
            .ThenBy(vc => vc.Timestamp)
            .ThenBy(vc => vc.OriginalText)
            .ToList();
    }

    /// <summary>
    /// Called from the manager window's click, possibly while this window is closed and before its next
    /// <c>OnSetup</c> builds new nodes, so it only stores the data; <c>OnUpdate</c> applies it to the list.
    /// </summary>
    public void ShowVoiceClips(string title, List<VoiceClipEntity> voiceClips, string npcKey, Action? onEditCharacter = null)
    {
        _onEditCharacter = onEditCharacter;
        var sorted = voiceClips
            .OrderBy(vc => vc.TextSource)
            .ThenBy(vc => vc.Timestamp)
            .ThenBy(vc => vc.OriginalText)
            .ToList();
        _voiceClipIdFilter = sorted.Select(vc => vc.Id).ToHashSet();
        _characterId = voiceClips.Count > 0 ? voiceClips[0].CharacterId : 0;
        _voiceClips = sorted;
        // Dataset just changed: the background task probes every clip and recounts.
        _savedCountDirty = true;
        _clipsNewGroup = true;
        _needsRebuild = true;

        if (!IsOpen)
            Toggle();

        Title = title;
    }

    private void ShowProgressBar(bool generating)
    {
        if (_progressBar != null)
            _progressBar.ActionText = ProgressActionText(generating);
    }

    private string ProgressActionText(bool generating)
    {
        if (generating)
            return _voiceClipManager.IsWaitingForLive
                ? VoiceClipGenerationText.WaitingForLiveText
                : Loc.S("Generating voice clips...");
        return _resultText ?? Loc.S("Generation progress");
    }

    private void UpdateProgressBar()
    {
        if (_progressBar == null) return;

        // Render synchronously from cache so the framework thread never blocks on
        // 2000x DB-query + File.Exists. The cache is invalidated on data-changing events
        // and refreshed on a background task, which also fills the per-clip row state.
        var total = _cachedTotalCount;
        var saved = _cachedSavedCount;
        var fraction = total > 0 ? (float)saved / total : 0f;
        _progressBar.SetProgress(fraction, $"{saved}/{total}");
        _progressBar.ActionText = ProgressActionText(_genRunning || _voiceClipManager.IsGenerating);

        if (_savedCountDirty && !_savedCountCalcRunning)
        {
            _savedCountDirty = false;
            _savedCountCalcRunning = true;
            // Snapshot: the field can be reassigned mid-task by ShowVoiceClips or a logged clip.
            var snapshot = _voiceClips;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var savedCount = 0;
                    foreach (var vc in snapshot)
                        if (ProbeClip(vc).HasAudio) savedCount++;
                    _cachedTotalCount = snapshot.Count;
                    _cachedSavedCount = savedCount;
                }
                finally
                {
                    _savedCountCalcRunning = false;
                }
            });
        }
    }

    // Kept local (intentionally shadows NativeNodeFactory.HeaderLabel): this window
    // offsets its labels by y=5, which the shared factory version does not.
    private static TextNode HeaderLabel(string text, float width)
    {
        var node = new TextNode
        {
            Size = new Vector2(width, 18),
            Position = new Vector2(0, 5),
            String = text,
            FontType = FontType.Axis,
            FontSize = 12,
        };
        node.AddTextFlags(TextFlags.Ellipsis);
        return node;
    }

    public override void Dispose()
    {
        try { _voiceClipManager.VoiceClipUpdated -= _onVoiceClipUpdated; } catch { }
        try { _db.VoiceClipLogged -= _onVoiceClipLogged; } catch { }
        try { _audioPlayback.CurrentMessageChanged -= _onCurrentMessageChanged; } catch { }
        base.Dispose();
    }
}
