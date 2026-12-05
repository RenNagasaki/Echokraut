# Voices tab: virtualized recycling list instead of pagination

Implementation plan: [2026-12-05-voices-virtual-list](../plans/2026-12-05-voices-virtual-list.md)

## Goal

The Voices tab of the config window shows all voices in one scrollable list that allocates only as many
row nodes as fit into the visible area and reuses them while scrolling (KamiToolKit `ListNode<T,TU>`).
Today every page builds up to 100 rows (checkbox, two labels, slider, button each) progressively over
several frames and disposes all of them on every page change, search or data refresh. Creating and
disposing ATK nodes is the source of a known crash class (use-after-free on click stacks,
`TextInputNode.Dispose` C0000005, lists empty after reopen). A recycled list removes that churn and the
page bar. The Voices tab is the pilot; Phonetics, Logs and the VC detail window follow in later plans
with the pattern established here.

## Starting point

- `NativeConfigWindow.VoiceSelection.cs` (728 lines): the Voices list (`_vsDataLists[3]`, an Echotools
  `ScrollingListNode`) is filled by `BuildVoicesPage` / `ContinueVoicesPageBuild` (10 rows per frame,
  `VsPageSize = 100`) with a header row and separator inside the scrolled panel; an Echotools
  `PaginationBar` below it, page change deferred through `_vsPendingVoicesPage`.
- Row content: enabled checkbox (`voice.IsEnabled`), voice name with `(Narrator)` suffix for the voice
  `NarratorVoicePolicy.Resolve` picks, read-only note, volume slider 0..200 (`voice.Volume * 100`),
  "Configure" button opening `NativeVoiceConfigWindow` (which sets `_vsVoicesNeedRebuild` on save).
- Search: `_vsUnifiedSearch` filters by name or note (case-insensitive), sorted by name.
- Dead code in the same file: the mapped NPC / player / bubble lists (`_vsDataLists[0..2]`, headers,
  filter rows, `StartMappedBuild`, `BuildMappedRow`, play/delete state, `_vsTestingButton`). `ShowVsPanel`
  is only ever called with index 3, so these lists are never shown (with the game-voice panel expanded
  at first view a hidden NPC list can still be built). `OnCharacterMapped` in `NativeConfigWindow.cs`
  only sets their rebuild flags.
- KamiToolKit (pin ed99707) provides `ListNode<T,TU>`: fixed static `TU.ItemHeight`, row count =
  `Height / (ItemHeight + ItemSpacing)`, rows created once with `new TU()`, `ItemData` / `SetNodeData`
  per scroll, `Refresh()` on every populate, `NodeReferenceData` passed to each row, `FullRebuild` when
  the height changes, `AutoResetScroll` on `Options` set. No KamiToolKit list item with interactive
  children (checkbox, slider, button) exists yet; this is the first.
- E2E stage `ui` reads the Voices list through the page bar: control kind `Pages` named `voices`
  (label `.../<total>`), steps `page:voices:next|prev` (`E2eSweepSteps.Pages`), parts `lists`
  (page walk, at least 101 rows), `reopen-lists` (total after reopen) and `search` (counts via the label).

## Scope

- New row view `VoiceListRowNode : ListItemNode<EchokrautVoice>, IListItemNode` with fixed height, one
  instance per visible row, all handlers reading the row's current `ItemData`.
- A context object passed through `NodeReferenceData` (narrator key, save callback, configure callback)
  so rows need no constructor dependencies.
- Pure helper `VoiceListView` (Helper/Functional): filter + sort for the search, row label with narrator
  suffix, slider <-> volume mapping. Unit-tested.
- Voices tab rebuilt on the list: static header row above the list (not scrolled), list fills the area
  where list + page bar were, empty-state text "No voices configured." kept, search keeps working,
  data refresh (Configure save, `VoicesMapped`) keeps the scroll position, a new search resets it.
- `PaginationBar` removed from the Voices tab entirely (it stays in Echotools and in the other windows).
- Dead mapped-list code (tabs 0-2) removed from `NativeConfigWindow.VoiceSelection.cs` and
  `NativeConfigWindow.cs`.
- E2E: a new control kind `List` (name, total rows, first visible row, visible row count) and steps
  `list:<name>:end` / `list:<name>:start`; parts `lists`, `reopen-lists` and `search` read the Voices
  count from it and walk the list by scrolling instead of paging. Phonetics and VCM stay on `Pages`.
- Docs (Windows CLAUDE.md + a `docs/claude/windows/` entry for the pattern), changelog EN/DE, tester
  checklist item.

## Out of scope

- Phonetics, Logs, VC detail window, VCM pagination (later plans; decision: variable-height lists there
  get one truncated line + click opens the full text).
- Changes to KamiToolKit or Echotools submodules (no edits; `PaginationBar` stays in Echotools).
- Inline editing of the note (stays read-only, edited in the Configure window).
- Any change to voice data, config format or `NativeVoiceConfigWindow`.

## Acceptance criteria

- [x] The Voices tab uses `ListNode<EchokrautVoice, VoiceListRowNode>`; no `PaginationBar`,
      `ScrollingListNode`, progressive build state (`_vsProgressive*`, `_vsPendingVoicesPage`,
      `VsPageSize`, `VsRowsPerFrame`) remains in `NativeConfigWindow.VoiceSelection.cs`.
- [x] Row nodes are created only by the list (`FullRebuild`): search, Configure save, `VoicesMapped`
      and scrolling create or dispose no row nodes (only `SetNodeData` / `Refresh`).
- [x] Every row handler (checkbox, slider, Configure) acts on the row's current `ItemData`; no handler
      captures a voice at construction. Setting values in `SetNodeData` uses `SetValueSilent`, so
      scrolling triggers no `OnChecked` / `OnValueUpdate` and no `_config.Save()`.
- [x] Narrator suffix, enabled state and volume shown in each row follow the data after scrolling and
      after a Configure save (rows refresh through `Refresh`, not only on `ItemData` change). Row layout
      inputs (Configure width) do not come from `ReferenceData`.
- [x] Search filters by name or note (case-insensitive), sorted by name, resets the scroll to the top;
      a data refresh keeps the scroll position clamped to `max(0, total - capacity)` (a shrinking list
      never shows empty rows); an empty result shows "No voices configured."; a reopened window shows
      the unfiltered list under its empty search field.
- [x] The static header row and separator are shown and hidden together with the list (hidden while
      the game-voice panel is expanded and on other tabs).
- [x] The volume slider shows the rounded value (`MathF.Round(volume * 100)`, a stored 0.29 shows 29).
- [x] The dead mapped NPC / player / bubble list code (tabs 0-2) is removed; `OnCharacterMapped`
      no longer sets flags nobody reads (or is removed with its subscription).
- [x] `VoiceListView` has unit tests with concrete expected values (filter by name, by note, case,
      empty term, no match, sort order; narrator label on exactly the resolved voice; slider mapping
      at 0, 100, 200, 0.29 -> 29 and clamping; `ClampFirstRow` at start, end, beyond end, short list).
- [x] E2E: `OwnedWindowControlKind.List` exists, `E2eSweepSteps.List` registers it plus
      `list:<name>:end|start`; the Voices tab registers `List("voices", ...)` instead of
      `Pages("voices", ...)`; parts `lists`, `reopen-lists`, `search` read the Voices list through the
      List control; a search waits for the expected total (no stale count accepted).
- [x] The E2E Voices scroll walk (`VoiceListWalkAsync`) scrolls to the end and back: the first visible
      row index moves to `total - visible` and back to 0, the visible texts at the end contain the last
      voice name of the sorted list and not the first; unit tests run it against the fake window (150
      rows pass, 50 rows fail) without wall-clock waits.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final plan tree.
- [x] Changelog `IMPROVEMENTS` entry in EN and DE for the version the commit gate requires, csproj
      `<Version>` / `EmbeddedResource` per the changelog rules; `Testing/checklist.json` has two
      `"new": true` items (scrolling the Voices list; a change in a scrolled row lands on exactly that
      voice), `ui-page` unchanged.
- [x] `Echokraut/Windows/CLAUDE.md`, `docs/claude/windows/recycled-lists.md`,
      `docs/claude/services/e2e-run-ui.md` and `GUIDE.md` (Voices tab) describe the new state.

## Post-merge checks

- E2E stage `ui` run in the game on the developer's test setup (parts `sweep`, `lists`, `reopen-lists`,
  `search`) green with the merged build; report frame numbers of `ui-lists:voices` against the last run
  with pagination when available.
- Developer check in the game (the one thing the E2E run cannot drive, mouse wheel and real clicks):
  the wheel over every column scrolls the list and changes no volume; after clearing a search the
  checkbox in the last visible row toggles on the first click; the second new checklist item. If the
  slider takes the wheel or a first click misses, that is a follow-up fix, not a reason to revert.

## Open questions

None.
