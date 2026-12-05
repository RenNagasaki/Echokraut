# Windows - recycled lists (`ListNode<T,TU>`)

Does not load by itself - read it before building or migrating a long list.

## Why
A `VerticalListNode`/`ScrollingListNode` with one node set per entry creates and disposes ATK nodes on every page,
search and refresh. That churn is the source of the crash class in this layer (use-after-free while a click is still
on the engine's stack, `TextInputNode.Dispose` C0000005, lists empty after reopen) and costs frames (the Voices tab built
100 rows x 5 nodes over 10 frames per page). KamiToolKit's `ListNode<T,TU>` creates only
`Height / (ItemHeight + ItemSpacing)` row views once and fills them with `SetNodeData` while scrolling. KamiToolKit itself
says: avoid `VerticalListNode` with more than 30 items.

## State
| List | Status |
|---|---|
| Voices tab (`NativeConfigWindow.VoiceSelection.cs`, row `VoiceListRowNode`) | recycled (plan 2026-12-05-voices-virtual-list) |
| Voice Clip Manager tree | virtualized `TreeListNode` (`voice-clip-manager.md`), still with a page bar |
| Phonetics, Logs, VC detail window | paginated, to be migrated |

Variable-height content (Logs: method + message wrap; VC detail: clip text) gets **one truncated line per row, a click
opens the full text** (developer decision 2026-12-05). `ListNode` only supports one static `TU.ItemHeight`.

## Pattern (Voices tab is the reference)
- **Row view** `XxxRowNode : ListItemNode<T>, IListItemNode` with `public static float ItemHeight`; children created once
  in the ctor, `DisableInteractions()` so only the children take clicks.
- **Layout inputs never via `ReferenceData`**: `ListNode.RebuildNodeList` sets `Size` (runs `OnSizeChanged`) before
  `ReferenceData`, and `Options` set never re-lays out. Measured widths go in as statics set before the list is created.
- **Dependencies via `NodeReferenceData`** (a context record: callbacks, narrator key, texts). `PopulateNodes` calls
  `Refresh()` on every row, so a new context shows on the next populate.
- **Handlers read `ItemData` at click time**, never a captured item; return on null item/context.
- **`SetNodeData` writes silently**: `CheckboxNode.SetValueSilent`, `SliderNode.SetValueSilent`; else scrolling fires
  `OnChecked`/`OnValueUpdate` and saves the config per row. Set `SliderNode.Range` before assigning `OnValueUpdate`
  (the `Range` setter re-sets `Value` and fires it).
- **List initializer before `Size`/`Position`**: `EnableSelection = false`, `AutoResetScroll = false`, `ItemSpacing`,
  `NodeReferenceData`, `PlaceholderStringTextId = 0` (else the game's "No results found." id 5494 may win),
  `PlaceholderString`.
- **Scroll position**: `AutoResetScroll = false`; read the first visible row before setting `Options`; a new search goes
  to row 0, a refresh keeps the row clamped to `max(0, total - capacity)` (`VoiceListView.ClampFirstRow`). A shrinking list
  without the clamp shows empty rows and a disabled scrollbar.
- **Every build ends with one scroll through the scrollbar path** (`ScrollBarNode.ScrollPosition = row * step`, then
  `ScrollBarNode.OnScrollChanged(read-back value)`): that is the list's own handler, which repopulates and refreshes the
  addon's collision list. The `Options` setter does not refresh collision, and `NodeBase.ParentAddon` is internal to
  KamiToolKit, so the window cannot call `UpdateCollisionNodeList` itself. Do not use `ResetScroll()` for this.
- **Static header** (column titles) sits above the list, outside it, and follows the list's visibility everywhere
  (add, hide, show, panels that cover it such as the expanded game-voice section).
- **E2E**: the window implements `IListScrollView` in a small adapter that reads the list at call time (never caches a
  list from a previous `OnSetup`); `FirstVisible` finds the row by `ReferenceEquals` (`EchokrautVoice.Equals` ignores
  case). Registered with `E2eSweepSteps.List(name, adapter)` -> control kind `List`, steps `list:<name>:end|start`
  (`docs/claude/services/e2e-run-ui.md`).
- **Pure logic in a tested helper** (`Helper/Functional/VoiceListView`: filter, sort, label, slider mapping, clamp);
  KamiToolKit nodes cannot be built in unit tests. `E2eUiChecks.VoiceMatches` repeats the filter rule on purpose: it is
  the independent E2E oracle, do not merge the two.

## Not verifiable without the game
Whether the mouse wheel over a slider scrolls the list or changes the volume, and whether the first click after a
search hits its row (tester checklist `ui-voices-scroll`, `ui-voices-scroll-edit`).
