# In-game E2E run: own windows (stage `ui`, B5 + C1-C4)

Moved verbatim from `e2e-run.md` on 2026-11-26 (size budget); the C1-C4 parts below are new. Never loads by itself.

**Own windows (B5)**, `Stages/UiStage.cs` + `UiStage.Sweep.cs` (stage `ui`, after `scenarios`, needs `first-time`, E2E config only): drives the windows through `E2eUiDriver` → `IOwnedWindowsService.Probe` (the window manager answers on the framework thread; texts read from the ATK tree by `Windows/E2eUi/AtkTextCollector`), judgements in `E2eUiChecks` (unit-tested). Parts `ui:commands` (`ICommandManager.ProcessCommand`: `/ek` `/ekconfig` `/ekfirst` `/ekdata` open + close their window, the seven `/ekt*` toggles flip and flip back), `:alias` (`/echokraut` registered — the tester checklist `inst-cmd` names it), `:backend-reopen` (Backend tab labels = every `Loc.S(key)` shown, identical after close + reopen; no remote field in Local, engine-only options per `EngineOptionScope`), `:engine-dropdown` (opened list read top to bottom = `TtsEngineAvailability.ForConfig`, the same source as the builder; none cut off), `:wizard` (`/ekfirst` on a finished config: Back to step 0, Remote → only the EK remote section, "Test connection" against the configured URL → "Connection successful", Next → summary; mode put back in `finally`), `:sweep` (every `IE2eSweepable` step of config, VCM (+ the detail window its first row opens) and Game Data Tools under `E2eFrameMonitor` op `ui-sweep`; a step error, a window that closes or a frame > 1000 ms fails), `:clamp` (pushed 80 % off bottom-right and top-left → ≥ 50 % per axis visible), `:loc` (non-English client: a seen text that is a `Loc` key with a different or no translation), `:changelog` (last: `LastSeenChangelogVersion` = `IChangelogService.PreviousVersion()` → self-reload (`E2eSelfReload`, phase unchanged, marks `ui-changelog*`) → popup opened by itself, title + subtitle `Echokraut <version>`, only this version unseen, no wizard → its "I've read it" step → reload → neither popup nor wizard within 10 s; the engine is waited for after each reload). `first-time` also reports `first-time:auto-open` (the wizard opened by itself after the reset reload). Sweep steps never change a setting (user decision 2026-11-25).

## Controls (C1-C4, 2026-11-26)
- Probe kind `Controls` (`IOwnedWindowsService.Probe` → `E2eSweepSteps.Controls`): `OwnedWindowControl(Name, Kind, Options,
  Selected, Min, Max, Value)` for `Pick` (dropdown), `Slider` (value read from the game's component), `Pages` (page index,
  last page, label `"101-120/120"`), `Input` (search field text), `Button` (`Value` 1/0 = `NodeState.IsEnabled`, what the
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
  thread — on it the 450 writes froze a frame for 2 s; mark `ui-seed`), then each page bar walked to its last page and back
  (`PagesAsync` polls until the label shows a count / the page moved), frame window per list (`ui-lists:<bar>`), VCM
  quest-type filter between seeded count and "All". The seed stays for `ui:search`, which removes it. Cleanup knows
  `phonetic:<original>`; character removal shared in `SelfTestTraces.RemoveCharactersNamed`.
- `ui:lang` (C2): `Loc.Override(lang)` (internal, restores on dispose; a reload resets it via `Loc.Init`) for every other
  plugin language; all windows reopened (nodes are built in `OnSetup`); Backend sections, engine dropdown
  (`EngineDropdownJudgement`, shared with `ui:engine-dropdown`), VCM, GDT. Fails on an English fallback
  (`E2eUiChecks.Untranslated`) or a text still in the client language (`StaleLanguage`); window titles are excluded
  (`OwnedWindowState.Title`: set once when the window object is built at plugin load). Engine availability by game language
  still follows the real client.
- `ui:search` (C4): Voices tab search (name or note, `E2eUiChecks.VoiceMatches`), no-match → "No voices configured.",
  cleared → all; VCM search `Echokraut Selftest 01` → exactly 10. The Voices tab today lists only voices (the NPC lists in it
  are hidden); NPC voice reassignment lives in "Edit Character" (`game-voice:npc-edit`).
- Opt-in stage `bubble-wait` (`start.sh --bubble-wait MIN`, request `bubbleWaitMinutes` 1-30): the user places the
  character first; the stage only waits (`BubbleScenario.WaitAsync`, shared with `scenarios:bubble`); no bubble = fail,
  the line must name its speaker.
- C3 parts live in `GameVoiceStage.Windows.cs` (`game-voice:assign-window`, `:npc-edit`, `:after-reload`): see
  `e2e-run.md` › Game voice.
