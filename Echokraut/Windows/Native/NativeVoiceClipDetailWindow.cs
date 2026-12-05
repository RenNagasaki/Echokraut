using System;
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

    private float _contentWidth;
    private ScrollingListNode? _panel;
    private TextButtonNode? _genToggleButton;
    private StatusProgressBar? _progressBar;
    private int _genDone;
    private int _genTotal;
    private CancellationTokenSource? _genCts;
    private bool _genRunning;
    // Written from generation continuations, shown by the throttled progress-bar update.
    private volatile string? _resultText;

    // Column widths (measured at setup)
    private float _colPlay;
    private float _colSource;
    private const float ColTimestamp = 85f;
    private float _colText;

    // Pagination
    private const int PageSize = 100;
    private PaginationBar? _paginationBar;

    /// <summary>E2E stage <c>ui</c>: next/previous page (play/generate/delete stay out: they act).</summary>
    E2eUi.E2eSweepSteps E2eUi.IE2eSweepable.SweepSteps() => new E2eUi.E2eSweepSteps().Pages("clips", _paginationBar);
    private bool _paginationPending;

    // Current data
    private List<VoiceClipEntity> _voiceClips = new();
    private HashSet<int>? _voiceClipIdFilter; // IDs from original filtered set
    private string _npcKey = "";
    private int _characterId;
    private bool _needsRebuild;
    // Per-NPC "Edit Character" action supplied by the manager window (it owns the edit popup).
    // Null when opened without an editable character; the button is a no-op in that case.
    private Action? _onEditCharacter;

    // None-mode hard-disable snapshot — flips IsEnabled on every Generate button when
    // HasLiveGeneration changes (CLAUDE.md: NodeFlags toggles every frame can crash).
    private bool? _liveGenSnapshot;
    private int? _playingVoiceClipId;
    private readonly Dictionary<int, bool> _audioExistsCache = new();
    private readonly Dictionary<int, (DynamicIconButtonNode playBtn, DynamicIconButtonNode genBtn, bool wasSaved)> _buttonImages = new();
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


    public NativeVoiceClipDetailWindow(
        IDatabaseService db,
        IVoiceClipManagerService voiceClipManager,
        IAudioPlaybackService audioPlayback,
        Configuration config)
    {
        _db = db;
        _voiceClipManager = voiceClipManager;
        _audioPlayback = audioPlayback;
        _config = config;

        _onVoiceClipUpdated = () =>
        {
            _audioExistsCache.Clear();
            _savedCountDirty = true;
        };
        _onVoiceClipLogged = () =>
        {
            if (_characterId > 0 && IsOpen)
            {
                ReloadFilteredVoiceClips();
                _paginationBar?.SetTotalItems(_voiceClips.Count, PageSize);
                _needsRebuild = true;
                _savedCountDirty = true;
                _audioExistsCache.Clear();
            }
        };
        _onCurrentMessageChanged = msg =>
        {
            if (msg == null) _playingVoiceClipId = null;
        };
        _voiceClipManager.VoiceClipUpdated += _onVoiceClipUpdated;
        _db.VoiceClipLogged += _onVoiceClipLogged;
        _audioPlayback.CurrentMessageChanged += _onCurrentMessageChanged;
    }

    private readonly Action _onVoiceClipUpdated;
    private readonly Action _onVoiceClipLogged;
    private readonly Action<Echokraut.DataClasses.VoiceMessage?> _onCurrentMessageChanged;

    protected override void OnFinalize(AtkUnitBase* addon)
    {
        try { _voiceClipManager.VoiceClipUpdated -= _onVoiceClipUpdated; } catch { }
        try { _db.VoiceClipLogged -= _onVoiceClipLogged; } catch { }
        try { _audioPlayback.CurrentMessageChanged -= _onCurrentMessageChanged; } catch { }
    }

    protected override void OnSetup(AtkUnitBase* addon, Span<AtkValue> atkValueSpan)
    {
        // Shift content up to remove empty tab bar space
        ContentPadding = new Vector2(8.0f, -20.0f);
        var pos = ContentStartPosition;
        var size = ContentSize;
        _contentWidth = size.X;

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
                    // Clear cache so throttled OnUpdate picks up new audio state
                    _audioExistsCache.Clear();
                    _savedCountDirty = true;
                },
                _genCts.Token).ContinueWith(t =>
            {
                _resultText = t.IsCompletedSuccessfully ? VoiceClipGenerationText.Summary(t.Result) : null;
                _genRunning = false;
                if (_genToggleButton != null) _genToggleButton.String = Loc.S("Generate All Unsaved");
                ShowProgressBar(false);
                _audioExistsCache.Clear();
                _savedCountDirty = true;
            });
        });
        btnRow.AddNode(_genToggleButton);

        // Delete all locally saved audio for the currently shown group.
        btnRow.AddNode(Button(Loc.S("Delete All Saved"), 140, () =>
        {
            if (_voiceClipManager.IsGenerating) return;
            // Defer to next frame — deletion triggers a panel rebuild (ATK use-after-free otherwise).
            _pendingAction = () =>
            {
                _audioPlayback.ClearQueue(TextSource.VoiceTest);
                _voiceClipManager.DeleteAllSaved(_voiceClips);
                _audioExistsCache.Clear();
                _savedCountDirty = true;
                _needsRebuild = true;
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

        // Circle buttons: play (28px) + regenerate (28px) in a group with 2px spacing
        _colPlay = 58f; // 28 + 2 + 28

        // Measure widest source name (only sources that actually appear in encounters)
        var measureTxt = new TextNode { FontType = FontType.Axis, FontSize = 12 };
        var sourceNames = new[] { "AddonTalk", "AddonBattleTalk", "AddonBubble", "Chat" };
        _colSource = 70f;
        foreach (var s in sourceNames)
        {
            var sw = measureTxt.GetTextDrawSize(s).X + 8;
            if (sw > _colSource) _colSource = sw;
        }
        measureTxt.Dispose();

        var hw = size.X - 16; // scrollbar offset
        _colText = hw - _colPlay - _colSource - ColTimestamp - 3 * 4;
        if (_colText < 80) _colText = 80;

        // Column headers (below the action-button row + the progress-bar row)
        var headerY = progRowY + 30;
        var headers = new HorizontalListNode
        {
            Position = new Vector2(pos.X, headerY),
            Size = new Vector2(hw, 20),
            ItemSpacing = 4,
        };
        headers.AddNode(Spacer(_colPlay, 20));  // Play + Regenerate button group
        headers.AddNode(HeaderLabel(Loc.S("Source"), _colSource));
        headers.AddNode(HeaderLabel(Loc.S("Timestamp"), ColTimestamp));
        headers.AddNode(HeaderLabel(Loc.S("Text"), _colText));
        AddNode(headers);

        var sepY = headerY + 20;
        var sep = new HorizontalLineNode
        {
            Position = new Vector2(pos.X, sepY),
            Size = new Vector2(size.X, 4),
        };
        AddNode(sep);

        // Pagination controls (ListItemB arrow style from GatheringNoteBook)
        // ContentPadding.Y is negative to shift content up, which inflates ContentSize.Y.
        // Compensate so the pagination bar stays inside the window bottom border.
        const float paginationH = 28f;
        var bottomOffset = Math.Abs(ContentPadding.Y);
        var pagY = pos.Y + size.Y - paginationH - bottomOffset;

        _paginationBar = new PaginationBar(
            new Vector2(pos.X, pagY), size.X,
            page => _needsRebuild = true);
        foreach (var node in _paginationBar.Nodes)
            AddNode(node);

        // Data panel (above pagination)
        var dataY = sepY + 6;
        var dataH = pagY - dataY - 4;
        _panel = new ScrollingListNode
        {
            Position = new Vector2(pos.X, dataY),
            Size = new Vector2(size.X, dataH),
            FitWidth = true,
            ItemSpacing = 2,
        };
        AddNode(_panel);

        // OnSetup may run again on a re-open after Close — at which point _voiceClips
        // is already populated from the prior ShowVoiceClips call. Re-seed the freshly
        // created pagination bar + flag a rebuild so the panel renders the current
        // selection's first page. ShowVoiceClips also sets _paginationPending; this is a
        // defensive belt-and-suspenders so neither pathway is missed.
        if (_voiceClips.Count > 0)
        {
            _paginationPending = true;
            _needsRebuild = true;
        }
    }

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

        if (_paginationPending && _paginationBar != null)
        {
            _paginationPending = false;
            _paginationBar.SetTotalItems(_voiceClips.Count, PageSize);
        }

        _paginationBar?.Update();

        if (_needsRebuild)
        {
            _needsRebuild = false;
            RebuildPanel();
            UpdateProgressBar();
        }

        // Throttled update: swap icons, tooltips, dim state, and progress bar
        _progressUpdateCounter++;
        if (_progressUpdateCounter >= 30)
        {
            _progressUpdateCounter = 0;
            UpdateProgressBar();

            var isGen = _voiceClipManager.IsGenerating;
            // None mode locks out everything that requires hitting the backend: the bulk
            // "Generate All Unsaved" button + every per-clip Generate/Regenerate icon,
            // plus the Play icon for unsaved clips (Play of an unsaved clip auto-generates).
            // Saved Play stays bright — the file already exists, no backend call needed.
            var liveGen = _config.HasLiveGeneration;
            var lockedOut = isGen || !liveGen;
            var liveGenChanged = _liveGenSnapshot != liveGen;

            // Bulk button — dimmed but not removed, so users can still see the batch operation
            // exists. In None mode it is really disabled, so the click is swallowed by ATK before
            // reaching the no-op generation gate.
            NodeState.SetEnabled(_genToggleButton, liveGen);

            try
            {
                var updates = new Dictionary<int, (DynamicIconButtonNode playBtn, DynamicIconButtonNode genBtn, bool wasSaved)>(_buttonImages);
                foreach (var (id, (playBtn, genBtn, wasSaved)) in updates)
                {
                    if (playBtn == null || genBtn == null) continue;
                    var nowSaved = GetAudioExists(_voiceClips.Find(vc => vc.Id == id)!);

                    // Play/Stop icon + tooltip swap
                    var isPlaying = _playingVoiceClipId == id;
                    playBtn.Icon = isPlaying ? CircleButtonIcon.Mute : CircleButtonIcon.Volume;
                    playBtn.Tooltip = isPlaying ? Loc.S("Stop voice clip")
                        : nowSaved ? Loc.S("Play voice clip")
                        : Loc.S("Generate and play voice clip");

                    // Gen icon + tooltip swap
                    genBtn.Icon = nowSaved ? CircleButtonIcon.Refresh : CircleButtonIcon.MusicNote;
                    genBtn.Tooltip = nowSaved ? Loc.S("Generate again") : Loc.S("Generate");

                    // Dim gen buttons + unsaved play buttons during batch OR in None mode
                    genBtn.ImageNode.Alpha = lockedOut ? 178f / 255f : 1f;
                    genBtn.ImageNode.MultiplyColor = lockedOut ? new Vector3(0.5f, 0.5f, 0.5f) : new Vector3(1f, 1f, 1f);
                    if (!nowSaved)
                    {
                        playBtn.ImageNode.Alpha = lockedOut ? 178f / 255f : 1f;
                        playBtn.ImageNode.MultiplyColor = lockedOut ? new Vector3(0.5f, 0.5f, 0.5f) : new Vector3(1f, 1f, 1f);
                    }
                    else if (wasSaved != nowSaved)
                    {
                        // Clip just got generated — restore play button brightness
                        playBtn.ImageNode.Alpha = 1f;
                        playBtn.ImageNode.MultiplyColor = new Vector3(1f, 1f, 1f);
                    }

                    // Hard-disable in None mode: gen always, play only when clip is unsaved
                    // (saved play just streams a local file and stays clickable). Apply on
                    // liveGen flip OR on saved/unsaved transition — IsEnabled writes flags
                    // and shouldn't run every cycle.
                    if (liveGenChanged || wasSaved != nowSaved)
                    {
                        // ApplyEnabled, not IsEnabled: these buttons take their click as a raw
                        // MouseClick on their ImageNode, which the component's disabled state does
                        // not cover. Input only — the dimming above is this block's own business.
                        genBtn.ApplyEnabled(liveGen);
                        playBtn.ApplyEnabled(liveGen || nowSaved);
                    }

                    // Update tracked state
                    if (wasSaved != nowSaved)
                        _buttonImages[id] = (playBtn, genBtn, nowSaved);
                }
                _liveGenSnapshot = liveGen;
            }
            catch { /* Buttons may be disposed during rebuild */ }
        }
        else
        {
            // Play/stop icon needs per-frame update for responsive feel
            try
            {
                foreach (var (id, (playBtn, _, _)) in _buttonImages)
                {
                    if (playBtn == null) continue;
                    playBtn.Icon = _playingVoiceClipId == id ? CircleButtonIcon.Mute : CircleButtonIcon.Volume;
                }
            }
            catch { }
        }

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

    public void ShowVoiceClips(string title, List<VoiceClipEntity> voiceClips, string npcKey, Action? onEditCharacter = null)
    {
        _onEditCharacter = onEditCharacter;
        _voiceClips = voiceClips
            .OrderBy(vc => vc.TextSource)
            .ThenBy(vc => vc.Timestamp)
            .ThenBy(vc => vc.OriginalText)
            .ToList();
        _voiceClipIdFilter = _voiceClips.Select(vc => vc.Id).ToHashSet();
        _npcKey = npcKey;
        _characterId = voiceClips.Count > 0 ? voiceClips[0].CharacterId : 0;
        _audioExistsCache.Clear();
        _buttonImages.Clear();
        // Dataset just changed — force a fresh saved-count compute on the next OnUpdate
        // tick. The interim `_cachedSavedCount/Total` shown for one frame are the previous
        // category's totals; that's fine because we ALSO show old totals immediately and
        // the recompute lands within ~0.5s.
        _savedCountDirty = true;
        // Always defer pagination init to OnUpdate. The Toggle() below can trigger OnSetup
        // to rebuild the addon's nodes (replacing _paginationBar with a fresh instance) —
        // any SetTotalItems we'd run synchronously here would then land on the stale, now-
        // orphaned bar, and the freshly-created bar would start at totalItems=0 and render
        // empty. The pending flag bridges the gap: OnUpdate runs after OnSetup completes,
        // sees the latest _paginationBar reference, and applies the count.
        _paginationPending = true;

        _needsRebuild = true;

        if (!IsOpen)
            Toggle();

        Title = title;
    }

    private unsafe void RebuildPanel()
    {
        if (_panel == null) return;

        // Hide any stuck tooltip before disposing nodes
        AtkStage.Instance()->TooltipManager.HideTooltip(0);

        _panel.Clear();
        _buttonImages.Clear();
        _audioExistsCache.Clear();
        // Force the next throttled tick to re-apply IsEnabled to the freshly created
        // buttons — the snapshot is window-level so it survives a page rebuild, which
        // would otherwise leave new buttons in their default enabled state.
        _liveGenSnapshot = null;

        var pageStart = _paginationBar!.CurrentPage * PageSize;
        var pageEnd = Math.Min(pageStart + PageSize, _voiceClips.Count);
        var w = _contentWidth - 16; // scrollbar

        if (pageEnd <= pageStart)
        {
            _panel.AddNode(Label(Loc.S("No voice clips found."), _contentWidth));
        }
        else
        {
            for (var i = pageStart; i < pageEnd; i++)
                _panel.AddNode(BuildVoiceClipRow(_voiceClips[i], w));
        }

        _panel.RecalculateLayout();
    }

    private HorizontalListNode BuildVoiceClipRow(VoiceClipEntity vc, float w)
    {
        var hasSaved = GetAudioExists(vc);
        var capturedVoiceClip = vc;
        var capturedKey = _npcKey;

        // Create text node first to measure wrapped height
        var textNode = new TextNode
        {
            Size = new Vector2(_colText, 18),
            Position = new Vector2(0, 5),
            // Raw stored text, placeholders included. Substituting the local player's name here
            // would suggest the clip belongs to this character — it does not, the row is
            // player-independent. It also made the same row read differently before and after
            // the first dialog of a session, because the substitution silently no-ops while the
            // player-name cache is cold.
            // Plan game-voice-reference §3/§6: mark clips generated from the game voice — they
            // stay on this PC (no .ekpack export, no Drive upload).
            String = hasSaved && _voiceClipManager.IsGameVoiceClip(vc)
                ? $"[{Loc.S("Game voice")}] {vc.OriginalText}"
                : vc.OriginalText,
            FontType = FontType.Axis,
            FontSize = 12,
            TextColor = LabelColor,
        };
        textNode.AddTextFlags(TextFlags.WordWrap | TextFlags.MultiLine);
        var textHeight = textNode.GetTextDrawSize(false).Y;
        var rowHeight = Math.Max(26f, textHeight + 8);

        var row = new HorizontalListNode { Size = new Vector2(w, rowHeight), ItemSpacing = 4 };

        // Play/Stop or Generate circle button (CircleButtons texture)
        var vcId = capturedVoiceClip.Id;

        // Play/Stop button — icon swapped in OnUpdate
        var playTooltip = hasSaved ? Loc.S("Play voice clip") : Loc.S("Generate and play voice clip");
        var playBtn = new DynamicIconButtonNode { Size = new Vector2(28, 28) };
        playBtn.Icon = CircleButtonIcon.Volume;
        playBtn.Tooltip = playTooltip;
        // Hover highlight + manual tooltip drive — see NativeVoiceClipManagerWindow for the
        // pattern. The Tooltip setter's auto-wired MouseOver fires on the wrapping component
        // which never gets events here, so we re-fire ShowTooltip from the ImageNode.
        var playNormalTint = new Vector3(1f, 1f, 1f);
        var playHoverTint = new Vector3(1.4f, 1.4f, 1.4f);
        playBtn.ImageNode.MultiplyColor = playNormalTint;
        playBtn.ImageNode.AddEvent(AtkEventType.MouseOver, () =>
        {
            playBtn.ImageNode.MultiplyColor = playHoverTint;
            playBtn.ShowTooltip();
        });
        playBtn.ImageNode.AddEvent(AtkEventType.MouseOut, () =>
        {
            playBtn.ImageNode.MultiplyColor = playNormalTint;
            playBtn.HideTooltip();
        });
        playBtn.OnClick = () =>
        {
            _pendingAction = () =>
            {
                if (_playingVoiceClipId == vcId)
                {
                    _voiceClipManager.StopPlayback();
                    _playingVoiceClipId = null;
                    return;
                }

                // Block generation while batch is running (playback still allowed)
                if (_voiceClipManager.IsGenerating && !GetAudioExists(capturedVoiceClip))
                    return;

                _playingVoiceClipId = vcId;
                if (GetAudioExists(capturedVoiceClip))
                    _voiceClipManager.PlayVoiceClip(capturedVoiceClip);
                else
                {
                    _resultText = null;
                    _voiceClipManager.GenerateForVoiceClip(capturedVoiceClip).ContinueWith(t =>
                    {
                        var result = t.IsCompletedSuccessfully ? t.Result : VoiceClipGenerationResult.BackendFailed;
                        _resultText = VoiceClipGenerationText.Single(result, capturedVoiceClip.Character?.Name ?? "");
                        if (result == VoiceClipGenerationResult.Generated)
                            _voiceClipManager.PlayVoiceClip(capturedVoiceClip);
                        else
                            _playingVoiceClipId = null;
                        _audioExistsCache.Clear();
                        _savedCountDirty = true;
                    });
                }
            };
        };

        // Generate / Regenerate button — icon swapped in OnUpdate
        var genTooltip = hasSaved ? Loc.S("Generate again") : Loc.S("Generate");
        var capturedHasSaved = hasSaved;
        var genBtn = new DynamicIconButtonNode { Size = new Vector2(28, 28) };
        genBtn.Icon = hasSaved ? CircleButtonIcon.Refresh : CircleButtonIcon.MusicNote;
        genBtn.Tooltip = genTooltip;
        var genNormalTint = new Vector3(1f, 1f, 1f);
        var genHoverTint = new Vector3(1.4f, 1.4f, 1.4f);
        genBtn.ImageNode.MultiplyColor = genNormalTint;
        genBtn.ImageNode.AddEvent(AtkEventType.MouseOver, () =>
        {
            genBtn.ImageNode.MultiplyColor = genHoverTint;
            genBtn.ShowTooltip();
        });
        genBtn.ImageNode.AddEvent(AtkEventType.MouseOut, () =>
        {
            genBtn.ImageNode.MultiplyColor = genNormalTint;
            genBtn.HideTooltip();
        });
        genBtn.OnClick = () =>
        {
            if (_voiceClipManager.IsGenerating) return;
            // Defer to next frame to avoid ATK use-after-free (delete triggers rebuild)
            _pendingAction = () =>
            {
                _audioPlayback.ClearQueue(TextSource.VoiceTest);
                _playingVoiceClipId = null;
                if (capturedHasSaved)
                    _voiceClipManager.DeleteAudioForVoiceClip(capturedVoiceClip);
                _resultText = null;
                _voiceClipManager.GenerateForVoiceClip(capturedVoiceClip).ContinueWith(t =>
                {
                    var result = t.IsCompletedSuccessfully ? t.Result : VoiceClipGenerationResult.BackendFailed;
                    _resultText = VoiceClipGenerationText.Single(result, capturedVoiceClip.Character?.Name ?? "");
                    _audioExistsCache.Clear();
                    _savedCountDirty = true;
                });
            };
        };

        // Wrap both buttons in a tight sub-row
        var btnGroup = new HorizontalListNode
        {
            Size = new Vector2(28 + 2 + 28, 28),
            ItemSpacing = 2,
            Position = new Vector2(0, 0),
        };
        btnGroup.AddNode(playBtn);
        btnGroup.AddNode(genBtn);
        _buttonImages[vcId] = (playBtn, genBtn, hasSaved);
        row.AddNode(btnGroup);

        // Source
        row.AddNode(Label(((TextSource)vc.TextSource).ToString(), _colSource));

        // Timestamp
        row.AddNode(Label(vc.Timestamp.ToLocalTime().ToString("MM/dd HH:mm"), ColTimestamp));

        // Text (word wrapped, dynamic height)
        textNode.Size = new Vector2(_colText, Math.Max(18, textHeight));
        row.AddNode(textNode);

        return row;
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
        // 2000× DB-query + File.Exists. The cache is invalidated on data-changing events
        // (clip updated/logged, dataset swap, generate-all batch step) and refreshed on a
        // background task — the bar shows the previous count for one frame after a change,
        // which is invisible in practice.
        var total = _cachedTotalCount;
        var saved = _cachedSavedCount;
        var fraction = total > 0 ? (float)saved / total : 0f;
        _progressBar.SetProgress(fraction, $"{saved}/{total}");
        _progressBar.ActionText = ProgressActionText(_genRunning || _voiceClipManager.IsGenerating);

        if (_savedCountDirty && !_savedCountCalcRunning)
        {
            _savedCountDirty = false;
            _savedCountCalcRunning = true;
            // Snapshot the current clip list — the field can be reassigned mid-task by
            // ShowVoiceClips. The snapshot is immutable for the duration of the calculation.
            var snapshot = _voiceClips;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var savedCount = 0;
                    foreach (var vc in snapshot)
                        if (_voiceClipManager.HasLocalAudio(vc)) savedCount++;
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

    private bool GetAudioExists(VoiceClipEntity vc)
    {
        if (_audioExistsCache.TryGetValue(vc.Id, out var exists))
            return exists;
        exists = _voiceClipManager.HasLocalAudio(vc);
        _audioExistsCache[vc.Id] = exists;
        return exists;
    }

    // ── Helpers ──────────────────────────────────────────────

    // Kept local (intentionally shadows NativeNodeFactory.Label/HeaderLabel): this window
    // offsets its labels by y=5, which the shared factory version does not.
    private static TextNode Label(string text, float width) => new()
    {
        Size = new Vector2(width, 18),
        Position = new Vector2(0, 5),
        String = text,
        FontType = FontType.Axis,
        FontSize = 12,
    };

    private static TextNode HeaderLabel(string text, float width)
    {
        var node = Label(text, width);
        node.AddTextFlags(TextFlags.Ellipsis);
        return node;
    }



    public override void Dispose()
    {
        base.Dispose();
    }
}
