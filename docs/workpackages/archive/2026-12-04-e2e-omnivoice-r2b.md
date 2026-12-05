# E2E parts for the open OmniVoice R2b items

Implementation plan: [2026-12-04-e2e-omnivoice-r2b](../plans/2026-12-04-e2e-omnivoice-r2b.md)

## Goal

The release test plan block R2b (OmniVoice diffusion steps, plugin 0.19.3.3 / installer ELI-1.3.4.0 / wrapper
0.0.3.0) still has items that were meant as hand checks in the game. The developer does not test on the live
install (2026-12-04): every in-game check runs through the unattended E2E run on its own E2E config. This work
turns the open R2b items into E2E parts, so one E2E run can tick them with evidence.

## Starting point

- E2E run `20261204-004108` (21/0/0) already proved: OmniVoice install + speech, `options:omnivoice-steps`
  (restart without download, installer `Mode:` line, `/health omnivoice_steps`), game voice on OmniVoice.
- Stage `ui` has `backend-reopen` (OmniVoice caption shown only for engine omnivoice), `engine-dropdown`
  (`EngineDropdownJudgement`: order as `TtsEngineAvailability.ForConfig`, nothing cut off), `wizard` (Remote mode only),
  `lang` (`Loc.Override` FR/JA, untranslated texts). Text probe: `OwnedWindowText` (text, node/draw width, wraps,
  screen x/y), no heights; `E2eUiChecks.DropdownProblem`, `ClampProblem`.
- The steps dropdown (`NativeEchokrauTtsBuilder.LocalInstanceNodes.OmniVoiceStepsDropDown`) has no sweep step, so no
  stage can open it. Status line text = `OmniVoiceStepsText.Status(...)`.
- 422 handling: `EchokrauTtsBackend.LogRefusal` logs a Warning `Generation refused: 422 ...: <detail>` (5xx = Error)
  and returns null; no E2E part exercises it.
- Mixed state (2) (installer older than ELI-1.3.4.0): `EchokrauTtsInstanceService` persists the steps without a
  restart; only unit-tested.

## Scope

1. Stage `ui`, part `ui:omnivoice-steps` (only when `BackendSelection` is EchokrauTTS, Local, `LocalInstall` and the
   active engine `omnivoice`; waits bounded for `InstanceRunning && ActiveOmniVoiceSteps != null`, else judges caption +
   dropdown only and expects the status line hidden). Backend tab and first-time wizard step 1 (EchokrauTTS + Local, never
   installing), each after scrolling the panel to its end: caption, selected option label and status line present; the
   status line equals `OmniVoiceStepsText.Status(...)`; none cut off horizontally (`Overflows`) or vertically (wrapping
   text taller than its node); no overlap with each other or a neighbouring text; the group and every text below it in
   the same section lie fully inside the panel's scroll clip. The open steps dropdown lists exactly the three option
   labels in order, none cut off. The engine dropdown's first entry is OmniVoice (Backend tab: list with unavailable
   engines, wizard: without). The same judgement again under `Loc.Override` French and Japanese (windows reopened).
2. Stage `ui`, part `ui:omnivoice-old-installer` (mixed state 2; same condition, engine running with `/health` read):
   both `InstalledInstallerVersion` (through `E2eOptions`, so cleanup restores it on every path) and the in-memory remote
   `IRemoteUrlService.Urls.InstallerVersion` set to `ELI-1.3.3.0`; the raw steps original kept in a mark; steps changed
   through `SetOmniVoiceSteps` -> raw value persisted; no restart, proved by all of: the Info log "not restarting",
   `InstanceStarting` false, `InstanceRunning` true for the whole (injectable) window, no new installer `Mode:` line;
   the Backend tab dropdown label shows the new option and the status line shows the mismatch text, judged also under
   FR/JA (vertical clip of the two-line text). Restore: raw steps written directly (no setter, no restart), remote
   version put back in `finally`; a stage restarted by a reload restores from the mark first.
3. Stage `engine`, part `refusal:omnivoice-no-transcript` (right after engine `omnivoice` passed, before the game-voice
   hook; no game-voice reference, `CharacterId = 0`): a copy of the first top-level voice-pack WAV with a non-empty `.txt`
   under `TtsPaths.EchokrauTtsSamples(root)` as `EkE2E_NoTranscript_<runId>.wav` (no voice refresh, the key goes into
   `Speaker.voice`; WAV and its future `.txt` in `CreatedIds` before the copy).
   (a) Wrapper default (ASR fallback on): one generation -> audio comes back and the wrapper wrote the `.txt` sidecar.
   (b) `asr_for_missing_ref_text` set to false in the E2E install root's wrapper `config.json` (original in a mark),
   engine restarted and ready, sidecar removed: one generation -> no audio, >= 1 Warning containing `refused: 422` in the
   generation's own log entries, 0 Error entries; then `config.json` put back, engine restarted and ready.
   Both files removed at the end. Voice-pack audio only, nothing from the game.
4. Docs: `docs/claude/services/e2e-run.md`, `e2e-run-ui.md`, `docs/plans/ingame-e2e.md` coverage; R2b items in
   `docs/pre-release-ingame-checklist.md` name the parts, and the 422 item states that it needs the ASR fallback off
   (default install transcribes).

## Out of scope

- Any hand test on the live install; running the E2E run itself is done by the main session after the merge
  (verification, not a criterion).
- The negative case "steps control hidden for other engines" in a run without omnivoice: already judged by
  `ui:backend-reopen` (`SectionProblems`) for whatever engine is active.
- Mixed state (1) (old plugin 0.19.3.2 after the `RemoteUrls` push): needs the released old plugin, stays a
  release-day item.
- The Dalamud hook failure after repeated self-reloads (`BufferAllocationException` in `SoundHelper`), wrapper
  changes, other engines, Remote mode.

## Acceptance criteria

- [x] `ui:omnivoice-steps` judges Backend tab + wizard in the client language and in French + Japanese as in Scope 1; skipped with a reason when the condition does not hold.
- [x] `ui:omnivoice-old-installer` judges Scope 2 with all four no-restart signals; `InstalledInstallerVersion`, remote installer version and raw steps are back on every path (pass, fail, restarted stage; cleanup for the top-level option).
- [x] `refusal:omnivoice-no-transcript` judges Scope 3 (a) and (b); throwaway WAV and sidecar are in `CreatedIds` before they can exist and are gone afterwards; `config.json` is back and the engine ready at the end.
- [x] Probe geometry: text sizes in the same (scaled) unit as positions; each text knows whether it lies fully inside its nearest clipping ancestor; panels have side-effect-free scroll steps; the steps dropdown has `dropdown:omnivoice-steps:open/close` in both windows, only while shown.
- [x] Unit tests with concrete values for every new judgement (overlap incl. scale 1.5, clip, vertical cut, exact option count, status/mismatch, no-restart signals, refusal log, restore paths), each red against a wrong input; no real-time waits.
- [x] `UiStage.Timeout` and `EngineStage.Timeout` include the new parts.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final tree.
- [x] Docs updated as in Scope 4.

## Post-merge checks

- E2E run on the gaming PC (test-switch build, `--test-wrapper`, `--engines omnivoice`, stages
  `preconditions,backup,reset,first-time,checks:local,engine,ui --restore`): the three new parts pass; evidence goes
  into R2b. Note: `ui:changelog` self-reloads twice; after repeated reloads in one game session Dalamud failed to hook
  `SoundHelper` (2026-12-04), so start the run in a fresh game session.

## Open questions

None. (Decided 2026-12-04: the transcript part checks both the default ASR path and the 422 path with ASR off.)
