# Windows - recycled lists (`ListNode<T,TU>`)

Does not load by itself - read it before building or migrating a long list.

## Why
A `VerticalListNode`/`ScrollingListNode` with one node set per entry creates and disposes ATK nodes on every page,
search and refresh. That churn is the source of the crash class in this layer (use-after-free while a click is still
on the engine's stack, `TextInputNode.Dispose` C0000005, lists empty after reopen) and costs frames (the Voices tab built
100 rows x 5 nodes over 10 frames per page). KamiToolKit's `ListNode<T,TU>` creates only
`Height / (ItemHeight + ItemSpacing)` row views once and fills them with `SetNodeData` while scrolling. KamiToolKit itself
says: avoid `VerticalListNode` with more than 30 items. Echokraut no longer uses the Echotools `PaginationBar` anywhere
(plan 2026-12-05-recycled-lists-rest); do not reintroduce it.

## State
| List | Implementation |
|---|---|
| Voices tab | `ListNode<EchokrautVoice, VoiceListRowNode>` (`NativeConfigWindow.VoiceSelection.cs`) |
| Phonetics tab | `ListNode<PhoneticCorrection, PhoneticsRowNode>` (`NativeConfigWindow.Phonetics.cs`), helper `PhoneticsListView` |
| Logs tab | ONE `ListNode<LogMessage, LogRowNode>` for all sources (`NativeConfigWindow.Logs.cs`), helper `LogListView` |
| VC detail window | `ListNode<VoiceClipEntity, VoiceClipDetailRowNode>` (`NativeVoiceClipDetailWindow.cs`), helper `ClipRowView` |
| Voice Clip Manager | `TreeListNode<VcRow, VoiceClipRowNode>` per tab, no pages, built off the frame thread (`voice-clip-manager.md`), helper `VcmTreeView` |

Variable-height content (log method + message, clip text) gets **one truncated line per row** (`OneLineText.Of` +
`TextFlags.Ellipsis`), **a click opens the full text** in the shared popup `NativeTextViewWindow` (developer decision
2026-12-05). `ListNode` only supports one static `TU.ItemHeight`.

## Shared pieces
- `RecycledListScrollView<T,TU>(Func<ListNode<T,TU>?>)`: the E2E `IListScrollView` of any `ListNode`; reads the list at
  call time (`OnSetup` replaces it), `FirstVisible` by `ReferenceEquals`, `ScrollTo` clamps (`RecycledListMath`).
- `RecycledListHover.Update(list)`: per-frame hover background for rows (see Hover).
- `NativeConfigWindow.SetRecycledListVisible(list, visible)`: hide/show with the collision fix (see Hidden list); the
  Voices, Phonetics and Logs lists share it and its `_collisionListStale` path.
- `RecycledListMath` (`ClampFirstRow`, `Capacity`), `OneLineText`, `TextViewChunks` in `Helper/Functional`.
- `NativeTextViewWindow` (id `OwnedWindowIds.TextView`): read-only popup owned by `NativeWindowManager`, passed to the
  config window and the VC detail window as `Action<string,string> showFullText`. `Show` is called from a row's click
  handler, so it never touches body nodes: closed -> `Open()` (`OnSetup` builds the body), open -> `_pendingShow`,
  applied in its `OnUpdate`. Body = one `TextNode` per `TextViewChunks.Split(text, 400)` chunk (a single MultiLine
  `TextNode` taller than ~500 px does not render). Its texts are verbatim for the E2E `loc` check.
- Config window partials: `AddPhoneticsSweep` / `AddLogsSweep` (sweep registration lives in the tab file) and
  `ResetPhoneticsListState` / `ResetLogsListState` (called by `ResetListBuildState` on reopen).

## Pattern (Voices tab is the reference)
- **Row view** `XxxRowNode : ListItemNode<T>, IListItemNode` with `public static float ItemHeight`; children created once
  in the ctor; rows with interactive children call `DisableInteractions()` so only the children take clicks.
- **Row click**: a `SelectableNode` fires `OnClick` (and the list's `OnOptionSelected`) only with `EnableSelection = true`,
  and the list copies its `EnableSelection` onto every row at creation. So: rows WITHOUT interactive children whose
  click means something (Logs) -> `EnableSelection = true`, `OnOptionSelected`; rows WITH `DisableInteractions()` ->
  `EnableSelection = false` (else the clickable cursor comes back on rows without events) and the click goes to a child
  (VC detail: the text node takes a raw `MouseClick`).
- **Layout inputs never via `ReferenceData`**: `ListNode.RebuildNodeList` sets `Size` (runs `OnSizeChanged`) before
  `ReferenceData`, and `Options` set never re-lays out. Measured widths go in as statics set before the list is created;
  widths derived from the row width are computed in `OnSizeChanged` (`VoiceListRowNode.VolumeWidth`, `LogRowNode.MessageWidth`).
- **Dependencies via `NodeReferenceData`** (a context record: callbacks, narrator key, texts). `PopulateNodes` calls
  `Refresh()` on every row, so a new context shows on the next populate.
- **Handlers read `ItemData` at click time**, never a captured item; return on null item/context.
- **`SetNodeData` is hot**: it runs for every visible row on every wheel tick. No DB queries or disk checks there (VC
  detail keeps a per-clip `(hasAudio, isGameVoice)` cache filled off the frame thread); values are written silently
  (`CheckboxNode.SetValueSilent`, `SliderNode.SetValueSilent`), else scrolling fires `OnChecked`/`OnValueUpdate` and saves
  the config per row; colours are set on every call (a recycled row must not keep the previous entry's colour). Set
  `SliderNode.Range` before assigning `OnValueUpdate` (the `Range` setter re-sets `Value` and fires it).
- **Per-row enabled state** (`DynamicIconButtonNode.ApplyEnabled` writes flags unconditionally): the row remembers the
  last applied state per item and writes only on a change; after a change the window refreshes the collision list once.
- **List initializer before `Size`/`Position`**: `EnableSelection` (see Row click), `AutoResetScroll = false`,
  `ItemSpacing`, `NodeReferenceData`, `PlaceholderStringTextId = 0` (else the game's "No results found." id 5494 may
  win), `PlaceholderString`.
- **Scroll position**: `AutoResetScroll = false`; read the first visible row before setting `Options`; a new search or
  filter goes to row 0, a refresh keeps the row clamped to `max(0, total - capacity)` (`RecycledListMath.ClampFirstRow`).
  A shrinking list without the clamp shows empty rows and a disabled scrollbar. Lists whose entries shift while new ones
  arrive (Logs) remember the first entry by reference, not by index.
- **Every build ends with one scroll through the scrollbar path** (`ScrollBarNode.ScrollPosition = row * step`, then
  `ScrollBarNode.OnScrollChanged(read-back value)`): that is the list's own handler, which repopulates and refreshes the
  addon's collision list. The `Options` setter does not refresh collision, and `NodeBase.ParentAddon` is internal to
  KamiToolKit. Do not use `ResetScroll()` for this.
- **Data from outside the frame**: a method another window calls (VCM -> `NativeVoiceClipDetailWindow.ShowVoiceClips`)
  may run while the target is closed and before its `OnSetup`; it only stores the data and sets a flag, `OnUpdate`
  sets `Options`, `OnSetup` re-arms the flag.
- **Hover highlight**: `DisableInteractions()` removes the row's MouseOver/MouseOut, and turning them back on gives the
  row a collision box under its controls (flicker, stolen clicks). Instead the window calls
  `RecycledListHover.Update(list)` each frame (cursor from `UIInputData.CursorInputs`, the game's `CheckCollision`, HUD
  scale included). Logs rows keep their native hover but use the helper too: a recycled row keeps a native hover after a
  wheel scroll until the mouse moves. Never call `ListNode.Update()` for this, it repopulates every row each frame.
- **Hidden list must drop its collision**: `ListNode`'s root sets `NodeFlags.HasCollision` (mouse wheel) and keeps it
  while hidden; in the addon's collision list it then swallowed every click of the tabs below it (all Backend-tab
  `[+]` toggles dead, found 2026-12-05). Hide = `IsVisible = false` + remove `HasCollision`, show = both back, then
  `addon->UpdateCollisionNodeList(false)` once in the window's `OnUpdate` (`SetRecycledListVisible`).
- **Static header** (column titles, filter rows) sits above the list, outside it, is built once and follows the list's
  visibility everywhere (add, hide, show, panels that cover it such as the expanded game-voice section).
- **E2E**: `RecycledListScrollView` registered with `E2eSweepSteps.List(name, view)` -> control kind `List`, steps
  `list:<name>:end|start`; full-text steps `text:<list>:open-first` (`docs/claude/services/e2e-run-ui.md`).
- **Pure logic in a tested helper** (filter, sort, label, slider mapping, clamp, icon choice); KamiToolKit nodes cannot
  be built in unit tests. The E2E oracles repeat the rules on purpose (`E2eUiChecks.VoiceMatches`, explicit comparers in
  the stage): they are independent, do not merge them with the helpers.

## Trees (`TreeListNode<T,TU>`, VCM)
- The root has NO `HasCollision` (only `ListNode` adds it): hiding is `IsVisible = false` only.
- `OnScrollUpdate` returns before its own `UpdateCollisionNodeList`: the VCM sets `_collisionListStale` after every
  `Options` assignment, `ScrollTo` and tab switch and refreshes once in `OnUpdate`. Dragging the scrollbar keeps
  KamiToolKit's behaviour (no refresh).
- `OnScrollUpdate` maps a pixel offset by counting every entry of every header, collapsed or not, while `PopulateNodes`
  skips collapsed entries: `VcmTreeView.ScrollOffset` is exact only without collapsed headers above the target.
- The `Options` setter keeps the private `scrollPosition` and `CollapsedEntries` without a clamp: a shrinking tree must be
  scrolled (clamped first header) or it shows nothing until the next scroll.
- The scrollbar clamps `ScrollPosition`; pass the read-back value to `OnScrollChanged`, the shown header decides.

## Not verifiable without the game
Whether the mouse wheel over a slider scrolls the list or changes the volume, whether the first click after a search
hits its row, hover, the click on a log row / clip text, clicks in other tabs after visiting a list (tester checklist
`ui-voices-scroll`, `ui-voices-scroll-edit` and the items of plan 2026-12-05-recycled-lists-rest).
