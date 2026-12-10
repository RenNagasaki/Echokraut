using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Echokraut.Helper.Functional;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Echokraut.Localization;
using Echokraut.Windows.E2eUi;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;
using KamiToolKit.UI.Nodes.Layout;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

public sealed unsafe partial class NativeConfigWindow : E2eUi.IE2eVerbatimTexts
{
    // ── Logs fields ──────────────────────────────────────────────────────────

    // Log sub-tab sources (matches ImGui version order). LiveOnly tabs disappear in None
    // mode — same rule as the Settings sub-tabs: anything that has no audio-file fallback
    // (Chat, Player Choices, Cutscene Choices, Backend communication) is meaningless when
    // there's no live generation backend running.
    private static readonly (string Label, TextSource Source, bool LiveOnly)[] LogTabs =
    {
        ("General",    TextSource.None,                       false),
        ("Dialogue",   TextSource.AddonTalk,                  false),
        ("Battle",     TextSource.AddonBattleTalk,            false),
        ("Chat",       TextSource.Chat,                       true),
        ("Bubbles",    TextSource.AddonBubble,                false),
        ("Cutscene",   TextSource.AddonCutsceneSelectString,  true),
        ("Choice",     TextSource.AddonSelectString,          true),
        ("Backend",    TextSource.Backend,                    true),
    };

    internal static int LogTabCount => LogTabs.Length;

    internal static string LogTabLabel(int index) => Loc.S(LogTabs[index].Label);

    private TabBarNode? _logsTabBar;
    // Live-generation snapshot for the Logs sub-tab bar — same gating pattern as the Settings
    // sub-tab bar: LiveOnly log tabs disappear in None mode and reappear when the user
    // switches back to a live backend.
    private bool? _logsTabsLiveGenSnapshot;
    private readonly bool[] _logsDirty = new bool[LogTabs.Length];

    private HorizontalListNode? _logsOptionsRow;
    private CheckboxNode? _logsDebugCheck;
    private CheckboxNode? _logsErrorCheck;
    private CheckboxNode? _logsId0Check;
    private CheckboxNode? _logsJumpCheck;
    private HorizontalListNode? _logsHeader;
    private HorizontalListNode? _logsFilterRow;
    private HorizontalLineNode? _logsSeparator;

    // One list for every source; _logsListSource says whose entries it holds (-1 = none yet).
    private ListNode<LogMessage, LogRowNode>? _logsList;
    private int _logsListSource = -1;
    private RecycledListScrollView<LogMessage, LogRowNode>? _logsListView;
    private readonly IListScrollView?[] _logsListViews = new IListScrollView?[LogTabs.Length];

    // First visible entry per source while another source is shown; by reference, new lines shift indices.
    private readonly LogMessage?[] _logsFirstEntry = new LogMessage?[LogTabs.Length];
    private readonly LogsFilterState?[] _logsBuiltFilter = new LogsFilterState?[LogTabs.Length];

    private readonly record struct LogsFilterState(
        string Method, string Message, string Id, bool ShowDebug, bool ShowError, bool ShowId0);

    IReadOnlySet<nint> E2eUi.IE2eVerbatimTexts.VerbatimRoots() =>
        _logsList == null
            ? new HashSet<nint>()
            : _logsList.OptionNodes.Select(row => (nint)(AtkResNode*)row).ToHashSet();

    private int _activeLogTab;

    // Filter state — shared by all sources, persists across list refreshes
    private string _logsFilterMethod  = "";
    private string _logsFilterMessage = "";
    private string _logsFilterId      = "";

    private void SetupLogs()
    {
        var w = _contentWidth;
        var x = _innerContentPos.X;
        var y = _innerContentPos.Y;

        _logsTabBar = new TabBarNode { Size = new Vector2(w, 32), Position = _topContentPos };

        _logsDebugCheck = Check(Loc.S("Show debug logs"), w, false, v => UpdateActiveLogConfig(cfg => cfg.ShowDebugLog = v));
        _logsErrorCheck = Check(Loc.S("Show error logs"), w, false, v => UpdateActiveLogConfig(cfg => cfg.ShowErrorLog = v));
        _logsId0Check = Check(Loc.S("Show ID 0 entries"), w, false, v => UpdateActiveLogConfig(cfg => cfg.ShowId0 = v));
        _logsJumpCheck = Check(Loc.S("Always jump to bottom"), w, false, v => UpdateActiveLogConfig(cfg => cfg.JumpToBottom = v));
        var clearButton = Button(Loc.S("Clear logs"), 100, () =>
        {
            _log.ClearLogs(LogTabs[_activeLogTab].Source);
            _logsFirstEntry[_activeLogTab] = null;
            _logsDirty[_activeLogTab] = true;
        });

        _logsOptionsRow = new HorizontalListNode { Size = new Vector2(w, 26), ItemSpacing = 8, Position = new Vector2(x, y) };
        _logsOptionsRow.AddNode(_logsDebugCheck);
        _logsOptionsRow.AddNode(_logsErrorCheck);
        _logsOptionsRow.AddNode(_logsId0Check);
        _logsOptionsRow.AddNode(_logsJumpCheck);
        _logsOptionsRow.AddNode(clearButton);
        y += 30;

        // ListNode rows are Width - 16 wide (scrollbar 8 + gap 8); header and filter columns match them.
        var rowW = w - 16;
        var messageW = LogRowNode.MessageWidth(rowW);
        _logsHeader = new HorizontalListNode { Size = new Vector2(rowW, 20), ItemSpacing = LogRowNode.Gap, Position = new Vector2(x, y) };
        _logsHeader.AddNode(HeaderLabel(Loc.S("Timestamp"), LogRowNode.TimestampWidth));
        _logsHeader.AddNode(HeaderLabel(Loc.S("Method"), LogRowNode.MethodWidth));
        _logsHeader.AddNode(HeaderLabel(Loc.S("Message"), messageW));
        _logsHeader.AddNode(HeaderLabel(Loc.S("ID"), LogRowNode.IdWidth));
        y += 22;

        _logsFilterRow = new HorizontalListNode { Size = new Vector2(rowW, 28), ItemSpacing = LogRowNode.Gap, Position = new Vector2(x, y) };
        _logsFilterRow.AddNode(Spacer(LogRowNode.TimestampWidth, 28));
        _logsFilterRow.AddNode(Input(Loc.S("Filter"), LogRowNode.MethodWidth, 40, _logsFilterMethod, v =>
        {
            _logsFilterMethod = v;
            _logsDirty[_activeLogTab] = true;
        }));
        _logsFilterRow.AddNode(Input(Loc.S("Filter"), messageW, 80, _logsFilterMessage, v =>
        {
            _logsFilterMessage = v;
            _logsDirty[_activeLogTab] = true;
        }));
        _logsFilterRow.AddNode(Input(Loc.S("Filter"), LogRowNode.IdWidth, 10, _logsFilterId, v =>
        {
            _logsFilterId = v;
            _logsDirty[_activeLogTab] = true;
        }));
        y += 30;

        _logsSeparator = Separator(w);
        _logsSeparator.Position = new Vector2(x, y);
        y += 6;

        var listH = _innerContentPos.Y + _innerContentSize.Y - y;

        // Everything before Size: setting Size creates the rows, which take EnableSelection and
        // NodeReferenceData at creation. Selection on: a row fires OnClick only when selectable.
        _logsList = new ListNode<LogMessage, LogRowNode>
        {
            EnableSelection = true,
            AutoResetScroll = false,
            ItemSpacing = 0,
            PlaceholderStringTextId = 0,
            PlaceholderString = Loc.S("No log entries."),
            OnOptionSelected = log => _showFullText(LogListView.Title(log), LogListView.FullText(log)),
            Size = new Vector2(w, listH),
            Position = new Vector2(x, y),
        };
        _logsListView ??= new RecycledListScrollView<LogMessage, LogRowNode>(() => _logsList);
        for (var i = 0; i < LogTabs.Length; i++)
        {
            var index = i;
            _logsListViews[i] ??= new SourceListScrollView(
                () => _activeLogTab == index && _logsListSource == index, _logsListView);
            _logsDirty[i] = true;
        }

        _logsTabsLiveGenSnapshot = _config.HasLiveGeneration;
        BuildLogsTabs(_logsTabsLiveGenSnapshot.Value);
    }

    private void UpdateActiveLogConfig(Action<LogSourceConfig> change)
    {
        change(_config.GetLogSource(LogTabs[_activeLogTab].Source));
        _config.Save();
        _logsDirty[_activeLogTab] = true;
    }

    partial void AddLogsSweep(E2eSweepSteps steps, int index)
    {
        steps.List($"logs/{LogTabs[index].Source}", _logsListViews[index]);
        if (index == 0)
            steps.Add("text:logs:open-first", OpenFirstVisibleLog);
    }

    private void OpenFirstVisibleLog()
    {
        if (_logsList is not { } list || FirstVisibleLog(list) is not { } log) return;
        list.OnOptionSelected?.Invoke(log);
    }

    private static LogMessage? FirstVisibleLog(ListNode<LogMessage, LogRowNode> list)
        => list.OptionNodes.FirstOrDefault(row => row.IsVisible && row.ItemData != null)?.ItemData;

    partial void ResetLogsListState()
    {
        _logsFilterMethod = "";
        _logsFilterMessage = "";
        _logsFilterId = "";
        _logsListSource = -1;
        Array.Clear(_logsFirstEntry);
        Array.Clear(_logsBuiltFilter);
    }

    /// <summary>
    /// (Re)populates the Logs sub-tab bar. LiveOnly tabs (Chat / Cutscene / Choice / Backend)
    /// are omitted in None mode — same rule as the Settings sub-tab bar. The per-source arrays
    /// keep their full size so source-indexed lookups (OnLogUpdated, per-source filters)
    /// stay valid; only the visible tab buttons shrink. Order is preserved by Clear()+AddTab.
    /// </summary>
    private void BuildLogsTabs(bool liveGen)
    {
        if (_logsTabBar == null) return;
        _logsTabBar.Clear();

        for (var i = 0; i < LogTabs.Length; i++)
        {
            if (LogTabs[i].LiveOnly && !liveGen) continue;
            var idx = i;
            _logsTabBar.AddTab(LogTabLabel(i), () => ShowLogPanel(idx));
        }

        // Restore the previously-active sub-tab when its tab still exists; otherwise snap to
        // General (index 0). Source indices stay the same regardless of which tabs are present.
        var activeStillVisible = !LogTabs[_activeLogTab].LiveOnly || liveGen;
        var targetIndex = activeStillVisible ? _activeLogTab : 0;
        _logsTabBar.SelectTab(LogTabLabel(targetIndex));
        // Only force-show the list if we're actually on the Logs top section. Otherwise this
        // rebuild (triggered by a mode flip while the user is on Settings) would re-show the
        // log list on top of whatever section is currently active, intercepting clicks.
        // _activeLogTab is still updated so a later ShowTopPanel(3) lands on the right sub-tab.
        if (_activeTopTab == 3)
            ShowLogPanel(targetIndex);
        else
            _activeLogTab = targetIndex;
    }

    private void AddLogsNodes()
    {
        AddNode(_logsTabBar!);
        AddNode(_logsOptionsRow!);
        AddNode(_logsHeader!);
        AddNode(_logsFilterRow!);
        AddNode(_logsSeparator!);
        AddNode(_logsList!);
    }

    private void ShowLogsSection(bool visible)
    {
        SetVisible(_logsTabBar, visible);
        if (visible)
            ShowLogPanel(_activeLogTab);
        else
            SetLogsBodyVisible(false);
    }

    private void SetLogsBodyVisible(bool visible)
    {
        SetVisible(_logsOptionsRow, visible);
        SetVisible(_logsHeader, visible);
        SetVisible(_logsFilterRow, visible);
        SetVisible(_logsSeparator, visible);
        SetRecycledListVisible(_logsList, visible);
    }

    private void ShowLogPanel(int index)
    {
        _activeLogTab = index;
        SetLogsBodyVisible(true);

        var logCfg = _config.GetLogSource(LogTabs[index].Source);
        _logsDebugCheck?.SetValueSilent(logCfg.ShowDebugLog);
        _logsErrorCheck?.SetValueSilent(logCfg.ShowErrorLog);
        _logsId0Check?.SetValueSilent(logCfg.ShowId0);
        _logsJumpCheck?.SetValueSilent(logCfg.JumpToBottom);

        _logsDirty[index] = true;
    }

    private void OnLogUpdated(TextSource source)
    {
        for (var i = 0; i < LogTabs.Length; i++)
        {
            if (LogTabs[i].Source == source)
                _logsDirty[i] = true;
        }
    }

    private void UpdateLogs()
    {
        if (_activeTopTab != 3) return;

        _log.UpdateMainThreadLogs();

        if (_logsDirty[_activeLogTab])
        {
            _logsDirty[_activeLogTab] = false;
            RefreshLogsList(_activeLogTab);
        }

        RecycledListHover.Update(_logsList);
    }

    /// <summary>
    /// Fills the shared list with the entries of source <paramref name="index"/> and scrolls once: to the end with
    /// "jump to bottom", to the top after a filter change, else back to the entry that was first visible.
    /// </summary>
    private void RefreshLogsList(int index)
    {
        var list = _logsList;
        var view = _logsListView;
        if (list == null || view == null) return;

        var source = LogTabs[index].Source;
        var logCfg = _config.GetLogSource(source);
        var filter = new LogsFilterState(
            _logsFilterMethod, _logsFilterMessage, _logsFilterId,
            logCfg.ShowDebugLog, logCfg.ShowErrorLog, logCfg.ShowId0);
        var filterChanged = _logsBuiltFilter[index] != filter;
        _logsBuiltFilter[index] = filter;

        // Read before Options: after a shrink no row is visible any more.
        var shown = FirstVisibleLog(list);
        if (_logsListSource >= 0 && _logsListSource != index)
            _logsFirstEntry[_logsListSource] = shown;
        var anchor = _logsListSource == index ? shown : _logsFirstEntry[index];
        _logsListSource = index;

        var options = LogListView.Filter(
            _log.GetLogsForSource(source), logCfg.ShowDebugLog, logCfg.ShowErrorLog, logCfg.ShowId0,
            _logsFilterMethod, _logsFilterMessage, _logsFilterId);
        list.Options = options;

        int target;
        if (logCfg.JumpToBottom) target = int.MaxValue;
        else if (filterChanged || anchor == null) target = 0;
        else target = Math.Max(0, options.FindIndex(log => ReferenceEquals(log, anchor)));
        // The Options setter does not refresh collision; ScrollTo runs the list's own scroll handler, which does.
        view.ScrollTo(target);
    }

    /// <summary>
    /// The E2E view of one log source: the shared list while it shows that source, an empty list otherwise.
    /// </summary>
    private sealed class SourceListScrollView(Func<bool> isShown, IListScrollView inner) : IListScrollView
    {
        public int Total => isShown() ? inner.Total : 0;
        public int FirstVisible => isShown() ? inner.FirstVisible : -1;
        public int VisibleRows => isShown() ? inner.VisibleRows : 0;

        public void ScrollTo(int firstRow)
        {
            if (isShown()) inner.ScrollTo(firstRow);
        }
    }
}
