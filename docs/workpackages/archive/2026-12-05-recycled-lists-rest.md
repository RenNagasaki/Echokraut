# Remaining paginated lists on recycled KamiToolKit lists, PaginationBar removed

Implementation plan: [2026-12-05-recycled-lists-rest](../plans/2026-12-05-recycled-lists-rest.md)

## Goal

Every long list of the plugin scrolls as one recycled list that allocates only the rows that fit and
reuses them while scrolling, like the Voices tab since plan `2026-12-05-voices-virtual-list`
(commits c6e5d64, db85a6a, 6f7414f). The remaining lists still build and dispose up to 100 rows of ATK
nodes per page, search, refresh or (Logs) every new log line; that churn is the crash class of this
layer (use-after-free while a click is on the engine stack, empty lists after reopen) and costs frames.
After this plan Echokraut no longer uses the Echotools `PaginationBar` anywhere (it stays in Echotools
for other plugins).

## Starting point

- Pattern, pitfalls and reference: `docs/claude/windows/recycled-lists.md`, `NativeConfigWindow.VoiceSelection.cs`,
  `VoiceListRowNode.cs`, `Helper/Functional/VoiceListView.cs`, `Windows/E2eUi/IListScrollView.cs`,
  `E2eSweepSteps.List`, `UiStage.VoiceListWalkAsync`.
- Phonetics tab (`NativeConfigWindow.Phonetics.cs`): `ScrollingListNode` + `PaginationBar` (100 per page), rows
  Original / Corrected / Delete built in `RebuildPhoneticsList`, two filter inputs and an add row above. E2E
  `Pages("phonetics")`.
- Logs tab (`NativeConfigWindow.Logs.cs`): eight per-source `ScrollingListNode` panels, each with its own
  `PaginationBar`; every refresh (`LogUpdated`, filter, page) clears the panel and rebuilds the collapsible filter
  options, column headers, filter inputs and up to 100 word-wrapped rows (10 per frame). Rows are reported to the
  E2E stage as verbatim texts (`IE2eVerbatimTexts`, `_logRows`). E2E `Pages("logs/<source>")`.
- Voice Clip detail window (`NativeVoiceClipDetailWindow.cs`): `ScrollingListNode` + `PaginationBar`, rows
  play/generate icon buttons (icons swapped in `OnUpdate` through `_buttonImages`), source, timestamp,
  word-wrapped clip text; handlers capture the clip at build time. E2E `Pages("clips")`.
- Voice Clip Manager (`NativeVoiceClipManagerWindow.cs`): two virtualized `TreeListNode<VcRow,VoiceClipRowNode>`
  (NPCs, Players), but still paged (100 NPCs per page) because the rows of each NPC are loaded from the DB on the
  framework thread, 5 NPCs per frame. E2E `Pages("npcs"|"players")`; `ui:lists`, `ui:reopen-lists`, `ui:search`
  and the quest filter read the NPC total from the page label.
- Variable-height content (log method + message, clip text): developer decision 2026-12-05, one truncated line
  per row, a click opens the full text. `ListNode` supports only one static `ItemHeight`.

## Scope

- Shared building blocks: a generic scroll adapter for `ListNode` lists (E2E `IListScrollView`), a generic per-frame
  row hover helper, a shared hide/show path that drops the hidden list's collision for every recycled list of the
  config window, `ClampFirstRow` in a list-neutral helper; the Voices tab switched to them (no behaviour change).
- One reusable read-only popup `NativeTextViewWindow` (title + full text, scrollable, verbatim for the E2E
  language check), owned by `NativeWindowManager`, used by the Logs tab and the VC detail window.
- Phonetics tab on `ListNode<PhoneticCorrection, PhoneticsRowNode>`; filters and add row unchanged above it.
- Logs tab on one `ListNode<LogMessage, LogRowNode>` shared by all sources (sub-tab switch swaps the options);
  filter options, column header and filter inputs become static nodes above the list, built once; one line per
  row, a click opens the full entry; "always jump to bottom" scrolls the list to its end.
- VC detail window on `ListNode<VoiceClipEntity, VoiceClipDetailRowNode>`; one line of clip text, a click on the
  text opens the full text; play/generate buttons keep their behaviour and read the row's current clip.
- VCM without pages: one tree per tab with all NPCs/players, rows built off the framework thread and applied in
  one `Options` assignment per build.
- E2E: `List` controls for `phonetics`, `logs/<source>`, `clips`, `npcs`, `players`; walks, reopen, search and quest
  filter on them; the `Pages` control kind, `E2eSweepSteps.Pages` and the page-label helpers removed.
- Docs, changelog EN/DE, tester checklist items per list.

## Out of scope

- Any edit in the submodules `KamiToolKit/`, `Echotools/`, `OtterGui/`, `echoscd/` (`PaginationBar` stays in Echotools).
- Data, schema or config format changes (a new `IDatabaseService` query is not planned; the VCM keeps its per-NPC
  queries, only moved off the framework thread).
- `NativeChangelogWindow` (a `ScrollingListNode` of text sections, not a paginated list) and the Game Data Tools window.
- Deploying to the Windows PC (never while an E2E run is active there; ask first).

## Acceptance criteria

- [x] `grep -rn "PaginationBar" Echokraut Echokraut.Tests --include='*.cs'` and
      `grep -rn "OwnedWindowControlKind.Pages\|\.Pages(\|page:.*:next\|PageTotal\|PageWalkProblem" Echokraut Echokraut.Tests --include='*.cs'`
      return nothing.
- [x] Phonetics, Logs and the VC detail window use `ListNode<T,TU>` with a row view whose static `ItemHeight` is
      one line; no `ScrollingListNode` and no progressive row build (`_logsProgressive*`, `LogsRowsPerFrame`,
      `LogsPageSize`, `PhonPageSize`, `PageSize`) remains in those files. Search, filter, refresh, `LogUpdated`,
      tab switch and scrolling create or dispose no row nodes (only `Options` / `SetNodeData` / `Refresh`).
- [x] Every row handler (phonetic Delete, clip play/generate, full-text click) acts on the row's current
      `ItemData` at click time; no handler captures an item at row build. Clip play/generate keep the deferred
      `_pendingAction` path.
- [x] Each `ListNode` list: initializer order per `recycled-lists.md` (`EnableSelection` false for rows with
      `DisableInteractions`, true only for Logs whose row click opens the entry, `AutoResetScroll = false`,
      `ItemSpacing`, `NodeReferenceData`, `PlaceholderStringTextId = 0`, `PlaceholderString` before `Size`);
      first visible row read before `Options`; a new search/filter goes to row 0, a refresh keeps the row clamped
      to `max(0, total - capacity)`; every build ends with exactly one scroll through the scrollbar path; layout
      inputs (measured widths) are statics set before the list is created, never `ReferenceData`.
- [x] Every hidden `ListNode` of the config window drops `HasCollision` and gets it back when shown, through one
      shared method that marks the collision list stale (Voices, Phonetics, Logs). The VCM trees (root without
      `HasCollision`) only hide, and the VCM refreshes the addon's collision list once after every `Options`
      assignment, `ScrollTo` and tab switch, because `TreeListNode` skips its own refresh (dragging the tree's
      scrollbar keeps today's behaviour; KamiToolKit is out of scope). Checked by code review in the audit; real
      clicks in other tabs after visiting each list are a post-merge check (the E2E run cannot click).
- [x] Rows with interactive children (Phonetics Delete, clip buttons) use `DisableInteractions` and get the hover
      background from the shared per-frame hover helper; no `ListNode.Update()` per frame.
- [x] Logs: one line per entry (timestamp, method, message, id; colour kept); a click opens `NativeTextViewWindow`
      with the full method + message; the filter options, header and filter inputs are built once in setup and
      survive refreshes without being recreated; "always jump to bottom" puts the last entry in view after a new
      line; the rows and the text view body are reported as verbatim texts to the E2E `loc` part.
- [x] VC detail: one line of clip text (game-voice prefix kept); a click on the text opens the full stored text
      (placeholders not substituted); play/stop/generate icons follow the clip shown in the row after scrolling.
- [x] VCM: no page bar; all NPCs (players) of the filter in one tree; the DB work of a build (quest-type pre-filter
      included) runs off the framework thread, a newer build cancels the older one and only the newest result is
      applied; search input is debounced on the trailing edge (250 ms, the last keystroke always builds) and clip events are
      coalesced (500 ms); filter/search/quest-type/tab change goes to the top,
      a refresh after a logged or generated clip keeps the first visible NPC (clamped).
- [x] VCM and VC detail window keep refreshing after being closed and reopened (event subscriptions no longer
      dropped in `OnFinalize`); the detail window never touches list nodes from `ShowVoiceClips` (data applied in
      `OnUpdate`, re-applied after `OnSetup`), and per-clip state (audio, game voice) is cached, never queried in
      `SetNodeData`.
- [x] `NativeTextViewWindow` is listed in `NativeWindowManager.OwnedWindows()` (clicks in it never advance the
      dialogue), has an `OwnedWindowIds` id, closes on X/Escape and shows texts of any length (split into chunks,
      no single `TextNode` taller than the ATK limit).
- [x] Pure logic in tested helpers with concrete expected values: `RecycledListMath.ClampFirstRow`,
      `OneLineText`, `TextViewChunks`, `PhoneticsListView`, `LogListView`, `ClipRowView`, `VcmTreeView`
      (see the plan's "Tests to add").
- [x] E2E: the windows register `List("phonetics")`, `List("logs/<source>")`, `List("clips")`, `List("npcs")`,
      `List("players")`; `ui:lists` walks Phonetics, VCM NPCs and the seeded NPC's clips to the end and back
      (first row at `total - visible`, for the tree the last header shown; last expected name shown, first not, back
      at 0; expected names from independent oracles, not the window helpers) and the General log list (mechanics
      only, "jump to bottom" off for the walk through `touchedOptions`); `ui:reopen-lists`, `ui:search` and the quest
      filter read totals from the List controls and wait for the expected total; `text:clips:open-first` opens the
      text view with the clip's stored text, `text:logs:open-first` with a `HH:mm:ss  Method` first line; the sweep
      closes the popup after each such step. Unit tests run the new walks against the fake window without
      wall-clock waits.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final plan tree.
- [x] Changelog `IMPROVEMENTS` entry EN and DE for the version the commit gate requires (csproj `<Version>` /
      `EmbeddedResource` per the changelog rules); `Testing/checklist.json` has the five `"new": true` items the
      plan lists (Phonetics, Logs incl. full text, VC detail incl. full text, VCM, other tabs take clicks), `ui-page`
      reworded for scrolling (id unchanged), no hint mentions paging, ids of existing items unchanged.
- [x] `Echokraut/Windows/CLAUDE.md`, `docs/claude/windows/recycled-lists.md`, `docs/claude/windows/voice-clip-manager.md`,
      `docs/claude/windows/config-window-and-wizard.md` (Logs), `docs/claude/services/e2e-run-ui.md` and `GUIDE.md`
      describe the new state; the "Pagination" section of `Echokraut/Windows/CLAUDE.md` is gone.

## Post-merge checks

- E2E stage `ui` on the developer's test setup (parts `sweep`, `lists`, `reopen-lists`, `search`, `loc`) green with
  the merged build; frame numbers of `ui-lists:<name>` reported against the last run with page bars. Only when no
  E2E run is active on the Windows PC, after asking.
- Developer check in the game (mouse wheel and real clicks, which the E2E run cannot drive): in each list the wheel
  scrolls smoothly to the end; the first click after a search/filter hits its row; hover highlight on Phonetics and
  clip rows; a log row and a clip text open the full text; after visiting Logs and Phonetics every Backend-tab
  `[+]` toggle and the Voices tab still take clicks; in the VCM with a large DB the window stays responsive while it
  loads; close and reopen the VCM, generate one clip in the detail window: the count and the icons update. A missed
  wheel or first click is a follow-up fix, not a reason to revert.

## Open questions

None.
