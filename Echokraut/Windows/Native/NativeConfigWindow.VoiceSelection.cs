using System;
using System.Linq;
using System.Numerics;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Localization;
using Echokraut.Windows.E2eUi;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;
using KamiToolKit.UI.Nodes.Layout;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

public sealed unsafe partial class NativeConfigWindow
{
    // ── Voice Selection fields ───────────────────────────────────────────────
    private TextInputNode? _vsUnifiedSearch;
    private string _vsUnifiedFilter = "";
    private string _vsBuiltFilter = "";

    private HorizontalListNode? _vsVoiceHeader;
    private HorizontalLineNode? _vsVoiceHeaderSep;
    private ListNode<EchokrautVoice, VoiceListRowNode>? _vsVoiceList;
    private VoiceListScrollView? _vsVoiceListView;

    private bool _vsVoicesNeedRebuild;
    private bool _vsVoicesBuilt;

    // Scroll panels reserve 16 px for the scrollbar.
    private const float ScrollbarWidth = 16f;

    private void SetupVoiceSelection()
    {
        var w = _contentWidth;

        var measure = new TextButtonNode { Size = new Vector2(80, 24), String = Loc.S("Configure") };
        VoiceListRowNode.ConfigureWidth = Math.Max(80f, measure.LabelNode.GetTextDrawSize(Loc.S("Configure")).X + 36);
        measure.Dispose();

        _vsUnifiedSearch = Input(Loc.S("Search..."), w, 80, "", v =>
        {
            _vsUnifiedFilter = v;
            _vsVoicesNeedRebuild = true;
        });
        // Below the collapsible "Game voice reference" toggle (NativeConfigWindow.GameVoice).
        _vsUnifiedSearch.Position = _topContentPos + new Vector2(0, GvToggleHeight);

        var headerY = _topContentPos.Y + GvToggleHeight + 30;
        var listY = headerY + 20 + 4 + 2;
        var listH = _topContentPos.Y + _topContentSize.Y - listY;

        // ListNode rows are Width - 16 wide (scrollbar 8 + gap 8); the header columns match them.
        var rowW = w - 16;
        _vsVoiceHeader = new HorizontalListNode { Size = new Vector2(rowW, 20), ItemSpacing = VoiceListRowNode.Gap, Position = new Vector2(_topContentPos.X, headerY) };
        _vsVoiceHeader.AddNode(HeaderLabel(Loc.S("En"), VoiceListRowNode.EnabledWidth));
        _vsVoiceHeader.AddNode(HeaderLabel(Loc.S("Voice Name"), VoiceListRowNode.NameWidth));
        _vsVoiceHeader.AddNode(HeaderLabel(Loc.S("Note"), VoiceListRowNode.NoteWidth));
        _vsVoiceHeader.AddNode(HeaderLabel(Loc.S("Volume"), VoiceListRowNode.VolumeWidth(rowW)));
        _vsVoiceHeader.AddNode(HeaderLabel("", VoiceListRowNode.ConfigureWidth));

        _vsVoiceHeaderSep = Separator(w);
        _vsVoiceHeaderSep.Position = new Vector2(_topContentPos.X, headerY + 20);

        // Everything before Size: setting Size creates the rows, which take EnableSelection and
        // NodeReferenceData at creation.
        _vsVoiceList = new ListNode<EchokrautVoice, VoiceListRowNode>
        {
            EnableSelection = false,
            AutoResetScroll = false,
            ItemSpacing = 0,
            NodeReferenceData = VoiceRowContext(),
            PlaceholderStringTextId = 0,
            PlaceholderString = Loc.S("No voices configured."),
            Size = new Vector2(w, listH),
            Position = new Vector2(_topContentPos.X, listY),
        };
        _vsVoiceListView ??= new VoiceListScrollView(this);
    }

    private VoiceListRowContext VoiceRowContext() => new(
        NarratorVoicePolicy.Resolve(_npcData.GetEchokrautVoices(), _config.NarratorVoice)?.BackendVoice ?? "",
        Loc.S("Narrator"),
        _config.Save,
        OpenVoiceConfig);

    private void AddVoiceSelectionNodes()
    {
        AddNode(_vsUnifiedSearch!);
        AddNode(_vsVoiceHeader!);
        AddNode(_vsVoiceHeaderSep!);
        AddNode(_vsVoiceList!);
    }

    private void ShowVoiceSelectionSection(bool visible)
    {
        // Expanded, the game-voice panel takes the place of the voice list.
        SetVisible(_gvToggle, visible);
        SetVisible(_gvPanel, visible && _gvExpanded);
        if (visible && _gvExpanded)
        {
            SetVisible(_vsUnifiedSearch, false);
            SetVoiceListVisible(false);
            return;
        }
        SetVisible(_vsUnifiedSearch, visible);
        SetVoiceListVisible(visible);
    }

    private void SetVoiceListVisible(bool visible)
    {
        SetVisible(_vsVoiceHeader, visible);
        SetVisible(_vsVoiceHeaderSep, visible);
        SetVisible(_vsVoiceList, visible);

        // Only build on first view — subsequent switches reuse existing nodes
        if (visible && !_vsVoicesBuilt)
            _vsVoicesNeedRebuild = true;
    }

    private void UpdateVoiceSelection()
    {
        if (_activeTopTab != 1) return;

        if (_vsVoicesNeedRebuild)
        { _vsVoicesNeedRebuild = false; _vsVoicesBuilt = true; StartVoicesBuild(); }
    }

    // ── Voices tab ───────────────────────────────────────────────────────────

    private NativeVoiceConfigWindow? _voiceConfigWindow;

    /// <summary>
    /// The voice-edit popup, exposed so <c>NativeWindowManager</c> can include it in the
    /// click hit-test that keeps NPC dialogue from advancing (see <c>WindowHitTest</c>).
    /// It is created on demand, so the manager cannot hold a reference of its own.
    /// </summary>
    internal KamiToolKit.Core.Primitives.NativeAddon.NativeAddon? VoiceConfigWindow => _voiceConfigWindow;

    private void StartVoicesBuild()
    {
        var list = _vsVoiceList;
        var view = _vsVoiceListView;
        if (list == null || view == null) return;

        var searchChanged = !string.Equals(_vsUnifiedFilter, _vsBuiltFilter, StringComparison.Ordinal);
        _vsBuiltFilter = _vsUnifiedFilter;

        list.NodeReferenceData = VoiceRowContext();
        list.PlaceholderString = Loc.S("No voices configured.");
        // Read before Options: after a shrink no row is visible any more and this would be -1.
        var first = view.FirstVisible;
        list.Options = VoiceListView.Filter(_npcData.GetEchokrautVoices(), _vsUnifiedFilter);
        // The Options setter does not refresh collision; ScrollTo runs the list's own scroll handler, which does.
        view.ScrollTo(searchChanged || first < 0 ? 0 : first);
    }

    private void OpenVoiceConfig(EchokrautVoice voice)
    {
        // Close existing window if open
        _voiceConfigWindow?.Dispose();

        _voiceConfigWindow = new NativeVoiceConfigWindow(
            voice, _config, _npcData, _voiceTest, _log,
            () => _vsVoicesNeedRebuild = true)
        {
            InternalName = "EKVoiceConfig",
            Title = $"Voice: {voice.VoiceName}",
            Size = new System.Numerics.Vector2(500, 700),
        };
        _voiceConfigWindow.Open();
    }

    /// <summary>
    /// The Voices list as the E2E stage <c>ui</c> reads and scrolls it. Reads the window's current list on every
    /// call, because <c>OnSetup</c> replaces it on each open.
    /// </summary>
    private sealed class VoiceListScrollView(NativeConfigWindow window) : IListScrollView
    {
        public int Total => window._vsVoiceList?.Options.Count ?? 0;

        public int FirstVisible
        {
            get
            {
                if (window._vsVoiceList is not { } list) return -1;
                var node = list.OptionNodes.FirstOrDefault(n => n.IsVisible && n.ItemData != null);
                if (node == null) return -1;
                var options = list.Options;
                for (var i = 0; i < options.Count; i++)
                    if (ReferenceEquals(options[i], node.ItemData)) return i;
                return -1;
            }
        }

        public int VisibleRows => window._vsVoiceList?.OptionNodes.Count(n => n.IsVisible && n.ItemData != null) ?? 0;

        public void ScrollTo(int firstRow)
        {
            if (window._vsVoiceList is not { } list) return;
            var step = VoiceListRowNode.ItemHeight + list.ItemSpacing;
            var capacity = (int)(list.Height / step);
            var clamped = VoiceListView.ClampFirstRow(firstRow, list.Options.Count, capacity);
            var bar = list.ScrollBarNode;
            bar.ScrollPosition = clamped * step;
            bar.OnScrollChanged?.Invoke((int)bar.ScrollPosition);
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Forgets which lists were built: <c>OnSetup</c> creates them anew on every open, while the "build only on first
    /// view" flags live on the window object and would otherwise leave the reopened lists empty.
    /// </summary>
    private void ResetListBuildState()
    {
        _vsVoicesBuilt = false;
        _vsUnifiedFilter = "";
        _vsBuiltFilter = "";
        _phonBuilt = false;
    }
}
