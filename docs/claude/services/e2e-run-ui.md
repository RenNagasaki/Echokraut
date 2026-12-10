# In-game E2E run: own windows (stage `ui`, B5 + C1-C4)

Moved verbatim from `e2e-run.md` on 2026-11-26 (size budget); the C1-C4 parts below are new. Never loads by itself.

**Own windows (B5)**, `Stages/UiStage.cs` + `UiStage.Sweep.cs` (stage `ui`, after `scenarios`, needs `first-time`, E2E config only): drives the windows through `E2eUiDriver` → `IOwnedWindowsService.Probe` (the window manager answers on the framework thread; texts read from the ATK tree by `Windows/E2eUi/AtkTextCollector`), judgements in `E2eUiChecks` (unit-tested). Parts `ui:commands` (`ICommandManager.ProcessCommand`: `/ek` `/ekconfig` `/ekfirst` `/ekdata` open + close their window, the seven `/ekt*` toggles flip and flip back), `:alias` (`/echokraut` registered — the tester checklist `inst-cmd` names it), `:backend-reopen` (Backend tab labels = every `Loc.S(key)` shown, identical after close + reopen; no remote field in Local, engine-only options per `EngineOptionScope`), `:engine-dropdown` (opened list read top to bottom = `TtsEngineAvailability.ForConfig`, the same source as the builder; none cut off), `:omnivoice-steps` + `:omnivoice-old-installer` (`UiStage.OmniVoice.cs`, release test plan R2b; only EchokrauTTS Local with engine `omnivoice`, else skipped), `:wizard` (`/ekfirst` on a finished config: Back to step 0, Remote → only the EK remote section, "Test connection" against the configured URL → "Connection successful", Next → summary; mode put back in `finally`), `:sweep` (every `IE2eSweepable` step of config, VCM (+ the detail window its first row opens) and Game Data Tools under `E2eFrameMonitor` op `ui-sweep`; a step error, a window that closes or a frame > 1000 ms fails), `:clamp` (pushed 80 % off bottom-right and top-left → ≥ 50 % per axis visible), `:loc` (non-English client: a seen text that is a `Loc` key with a different or no translation; texts the probe marks `Verbatim` stay out: data a window shows as it is, reported by the window through `IE2eVerbatimTexts` (today the Logs tab rows, English by rule; run 20261205-030131 failed on the log message "Done")), `:changelog` (last: `LastSeenChangelogVersion` = `IChangelogService.PreviousVersion()` → self-reload (`E2eSelfReload`, phase unchanged, marks `ui-changelog*`) → popup opened by itself, title + subtitle `Echokraut <version>`, only this version unseen, no wizard → its "I've read it" step → reload → neither popup nor wizard within 10 s; the engine is waited for after each reload). `first-time` also reports `first-time:auto-open` (the wizard opened by itself after the reset reload). Sweep steps never change a setting (user decision 2026-11-25).

## Controls (C1-C4, 2026-11-26)
- Probe kind `Controls` (`IOwnedWindowsService.Probe` → `E2eSweepSteps.Controls`): `OwnedWindowControl(Name, Kind, Options,
  Selected, Min, Max, Value)` for `Pick` (dropdown), `Slider` (value read from the game's component), `List` (a recycled
  list through `IListScrollView`: `Min` = first visible row, `Max` = total rows, `Value` = visible rows; steps
  `list:<name>:end|start`, prefix `list:` because it targets a list control, `scroll:<panel>:end` stays for scroll panels;
  names `voices`, `phonetics`, `logs/<TextSource>` (answers only while that source is the active sub-tab, total 0 for one
  frame after the tab step), `npcs`, `players` (VCM trees: rows = NPC headers), `clips` (VC detail); the `Pages` kind is
  gone with the page bars, plan 2026-12-05-recycled-lists-rest), `Input` (search field text), `Button` (`Value` 1/0 = `NodeState.IsEnabled`, what the
  window's `Dim` last applied). Never listed in `Names`, so the side-effect-free sweep never runs them. Steps:
  `pick:<name>:<index>` (Uncollapse → `SelectedOption` → the window's `OnOptionSelected` → `RefreshLabel` → Collapse, the
  path of a click), `slide:<name>=<value>` (`Value` setter + `OnValueUpdate`, like a drag), `type:<name>=<text>` (component
  text + `OnInputReceived`), `Command(prefix, Action<string>)` for clicks with an argument
  (`OwnedWindowActions.EditCharacter(name)` on the VCM). Parser: `E2eSweepSteps.ParseControlStep` (unit-tested).
- What may be a control: a pick only where it has no lasting effect (VCM quest-type filter, GDT quest type / package
  language, everything in "Edit Character" until Save). Config sliders save at once: allowed on the E2E config (user
  decision 2026-11-26) when the original is in `touchedOptions` first and comes back. Backend/engine/Pocket dropdowns and
  the per-row voice pick stay out.
- `ui:controls`: every pick (max 8 per dropdown, then the original) — holds and shows the entry (a dropdown scrolled out of
  its list is judged only on what it holds; GDT "Import / Export" is expanded first via
  `NativeGameDataToolsWindow.ImportExportToggleStep`); the four config sliders to min/max/middle/original (shown value +
  option); the three 3D sliders share `Voice3DAudibleRange`: moved in one, the others show it after a reopen.
- `ui:lists`: `E2eListSeed` (120 `Echokraut Selftest NNN` NPCs, one clip each with quest types MSQ/Side/None in turn, 110
  clips on 001, 110 phonetics `EkE2ElistNNN`; every id in `CreatedIds` before the write, written **off** the framework
  thread — on it the 450 writes froze a frame for 2 s; mark `ui-seed`), then every list scrolled to its end and back
  (`ListWalkAsync` / `VoiceListWalkAsync`, judged by `ListScrollProblem`: first row at `total - visible`, last expected name
  shown, first not, back at 0), frame window per list (`ui-lists:<name>`): `voices` (oracle `_voices()`), `phonetics`
  (oracle `phoneticOriginals`), `npcs` (oracle `npcHeaders` = `Name  |  Gender  |  Race`; the stage sorts the oracles itself
  with `StringComparer.OrdinalIgnoreCase`, never through the window helpers), `clips` (VCM `type:search=Echokraut Selftest
  001`, wait for `npcs` total 1, `tree:open-first-row`, then the detail window; ends `UiStage.SeededClipRange`, pinned
  against the seed by `E2eListSeedTests`), `logs/None` (rows only, at least 1; "jump to bottom" off for the walk through
  `E2eOptions` `LogSource:None:JumpToBottom` in `touchedOptions`, up to 3 end steps because the run keeps logging). Full
  text: `text:clips:open-first` -> popup `OwnedWindowIds.TextView` body equals the stored clip text
  (`E2eUiChecks.FullTextProblem`); `text:logs:open-first` -> first line `HH:mm:ss  <title>`, second not empty
  (`LogEntryTextProblem`). The Voices parts fold the game-voice section for the walk and unfold it again
  (`WithGameVoiceCollapsedAsync`). All waits run on `UiStage`'s injected `TimeProvider` plus an attempt cap. VCM quest-type
  filter (List totals) between seeded count and "All". The seed stays for `ui:search`, which removes it. Cleanup knows
  `phonetic:<original>`; character removal shared in `SelfTestTraces.RemoveCharactersNamed`.
- `ui:lang` (C2): `Loc.Override(lang)` (internal, restores on dispose; a reload resets it via `Loc.Init`) for every other
  plugin language; all windows reopened (nodes are built in `OnSetup`); Backend sections, engine dropdown
  (`EngineDropdownJudgement`, shared with `ui:engine-dropdown`), VCM, GDT. Fails on an English fallback
  (`E2eUiChecks.Untranslated`) or a text still in the client language (`StaleLanguage`); window titles are excluded
  (`OwnedWindowState.Title`: set once when the window object is built at plugin load). Engine availability by game language
  still follows the real client.
- Language rounds (`ui:lang`, both OmniVoice parts) switch through `UiStage.ForeignLanguage`, never `Loc.Override` directly: texts read
  during such a round stay out of part `loc`, which judges the client language only (run 20261204-184819: the French
  "Dialogue", identical to the English key, failed `loc` in a German client).
- `ui:search` (C4): Voices tab search (name or note, `E2eUiChecks.VoiceMatches`), no-match → "No voices configured.",
  cleared → all; on the List control `TypeAndCountAsync` waits until the total equals the expected count (no-match = 0), so a
  stale total right after typing is never accepted; VCM search `Echokraut Selftest 01` → exactly 10. The Voices tab lists only voices (the old NPC lists in it
  were removed 2026-12-05); NPC voice reassignment lives in "Edit Character" (`game-voice:npc-edit`).
- `ui:gv-detail-first-tab` (before `sweep`; first open of the detail only in a run WITHOUT `game-voice`, which opens
  it earlier in the same load): game-voice opt-in on (options restored after), list window, `detail:characters:open-first`,
  wait up to `DetailLookupWait` for the effective-tokens line, snapshot; then `tab:npc-ids` + `tab:character`, snapshot
  again. Fails on a text only the first snapshot has, on a tab-1..5 label/placeholder, or on a missing `Display
  name`/`Comment`. With the opt-in off run 20261206-022651 did not reproduce the overlap the developer saw.
- `ui:reopen-lists`: every seeded list closed and reopened, then only its tab: Voices, Phonetics and VCM read their List
  control total (`ListAsync`; game-voice section folded for the Voices read); each must show at least its seeded rows
  without a search. Before the VCM reopen `NarrowVcmAsync` types `VcmTerm` and picks a quest type, then closes: the
  reopened window builds empty controls and must filter like them (`OnSetup` resets search and quest type; found 2026-12-06).
- Sweep: the `text:<list>:open-first` steps open the full-text popup; after each the sweep waits for it, counts its texts as
  seen (part `loc`; the body is verbatim) and closes it.
- Game voice characters (2026-12-05): `EKGameVoiceCharacters` is a swept top-level window; a table in `UiStage.Sweep.cs`
  maps list windows to their detail window, so the detail opened by the first row (`EKGameVoiceCharacterDetail`, like
  `VoiceClipDetail` for the VCM) is swept and closed too. Steps and controls: `docs/claude/windows/game-voice-characters.md`.
- Opt-in stage `bubble-wait` (`start.sh --bubble-wait MIN`, request `bubbleWaitMinutes` 1-30): the user places the
  character first; the stage only waits (`BubbleScenario.WaitAsync`, shared with `scenarios:bubble`); no bubble = fail,
  the line must name its speaker.
- C3 parts live in `GameVoiceStage.Windows.cs` (`game-voice:assign-window`, `:npc-edit`, `:after-reload`): see
  `e2e-run.md` › Game voice.

## OmniVoice steps parts (R2b, 2026-12-04)

- Probe geometry (`OwnedWindowText`): sizes are multiplied by `addon->Scale`, so they share the unit of `ScreenX/Y`;
  `NodeHeight`/`DrawHeight`; `InClip` = the text lies inside the intersection of every `NodeFlags.Clip` ancestor
  (scroll panels), passed down to children only, never to siblings. Math in `ProbeGeometry` (unit-tested), the unsafe
  collector only reads node fields.
- Sweep steps: `scroll:backend:end|start`, `scroll:wizard:end|start` (Echotools `ScrollingListNode.ScrollPosition`
  `int.MaxValue`/`0`), `dropdown:omnivoice-steps:open|close` (config window: while the engine is `omnivoice`; wizard: the
  wizard's engine and steps dropdowns only while the node is visible).
- `ui:omnivoice-steps`: waits (`statusWait`, 30 s) for `InstanceRunning` + `/health` steps, else expects the status line
  hidden. Per language (client, then French + Japanese through `Loc.Override`, windows reopened): Backend tab via
  `E2eBackendTab.ReadOmniVoiceStepsAsync` (expand, scroll to the end, open/close the steps dropdown, scroll back, fold
  back) and wizard step 1 (EchokrauTTS + Local through the controller, never installing; engine/mode put back).
  `E2eUiChecks.OptionGroupProblem`: caption, selected label and `OmniVoiceStepsText.Status(...)` shown, every other status
  absent, none cut (`Overflows`, `CutVertically`, `!InClip`), no overlap by index (`OverlapProblem`), every text below
  up to the next `[+]`/`[-]` header inside the clip. `FullDropdownProblem`: exactly the three options, each `InClip`.
  First engine entry must be `omnivoice` (Backend tab with unavailable engines, wizard without).
- `ui:omnivoice-old-installer` (mixed state 2): marks `ui-omnivoice-steps` (raw steps) and `ui-omnivoice-remote-installer`
  first; `InstalledInstallerVersion` through `E2eOptions` and the in-memory `IRemoteUrlService.Urls.InstallerVersion` set
  to `ELI-1.3.3.0`; `SetOmniVoiceSteps(other value)`; judged by `E2eUiChecks.NoRestartProblems`: Info entry with
  "not restarting" among the Backend log entries added after a snapshot (event id 0, so found by text), never
  `InstanceStarting`, never down during `noRestartWindow` (10 s), no new installer `Mode:` line; then the mismatch text in
  full in client language, French, Japanese. Put back on every path (raw steps written directly, no restart); a stage
  restarted by a reload restores from the marks first.
