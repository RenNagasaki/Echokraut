# E2E parts for the open release test plan items + remove the AllTalk new install

Implementation plan: [2026-12-07-release-testplan-e2e-automation](../plans/2026-12-07-release-testplan-e2e-automation.md)

## Goal

Five open items of the release test plan (`docs/pre-release-ingame-checklist.md`, block "Release-Testplan")
are still checked by hand although the in-game E2E run can check them (docs/todo.md item 4). Each gets an
E2E part; the items are then ticked from real E2E runs on the gaming PC. In the same plan the plugin stops
offering a NEW AllTalk install (user decision 2026-12-07): the AllTalk download answers 404, the only zip
is a draft release, and EchokrauTTS replaced AllTalk. Existing AllTalk installs keep working (start, stop,
remote).

## Starting point

- E2E run: `Echokraut/Services/SelfTest/E2e/` (docs `docs/claude/services/e2e-run*.md`). The engine loop
  already records per engine idle/generation frames (`E2eFrameMonitor`: mean fps, p95, max, hitches) and
  GPU (`NvidiaSmiGpuProbe`); `E2eInstallerLog` reads `EchokrautLocalInstaller.log` (Mode lines, NDJSON,
  `tts request start/done`). The wrapper writes `tts request done: job=... first=<s>s parts=<n>`
  (`echokrautts/wrapper/src/engine.py` `_log_timing`).
- Qwen first-word latency was only measured as the plugin's first-16-KB time (1.2 s / 0.5 s, run
  `20261125-133923`), not the wrapper's `first`.
- Pocket fr/ja fallback (B10) is covered only through the wrapper CLI (`tools/e2e/wrapper-cli.sh`). The
  plugin sends `--language` from `IEchokrauTtsInstanceService.ClientLanguageCode` (client language, DE on
  the test PC); Pocket's catalog languages are de/en/es/fr/it/pt, so ja is blocked by the plugin
  (`ConfiguredEngineBlockedByLanguage`, `LanguageBlockedStatus`).
- Engine switch: `scenarios:alltalk-off` covers EchokrauTTS -> AllTalk without an AllTalk install. The
  opposite direction with a running AllTalk is open; a real AllTalk cannot be installed any more.
- Dialog voice dropdown (`DialogTalkController`) exists only while a Talk addon is open; the E2E run must
  not interact with NPCs. Its rebuild logic (speaker key, `INpcDataService.VoicesRevision`, assigned voice
  key, `VoiceOptionList`) sits inline in the controller.
- FPS item: "same place, XTTS vs Qwen 0.6B vs 1.7B: idle fps, minimum during generation, GPU load".
- AllTalk install: `IAlltalkInstanceService.Install` (+ install custom data), called from
  `NativeAlltalkBuilder` (Backend tab) and `FirstTimeWizardController`; it passes `RemoteUrls.AlltalkUrl`
  to the installer's `install` mode.

## Scope

1. Part `latency:<engine>` for `qwen-0.6b` and `qwen-1.7b`: 3 no-cache generations, `first=` read from the
   wrapper's `tts request done` line of each generation ("wrapper `first`", not the plugin's "first 16 KB");
   median <= 1.0 s passes (user decision after the runs: ~0.9 s with the game rendering at 60 fps; the old
   test plan text said ~0.3 s), values reported.
2. Part `options:pocket-language`: E2E-only client-language override in `IEchokrauTtsInstanceService`;
   Pocket 6 layers with `fr` -> NDJSON key `pocket.layers_fallback`, Mode line `language=fr`, ready, a French
   line generates audio; `ja` -> after a stop, the plugin refuses to start (status = `LanguageBlockedStatus`, no process,
   port closed); override, layers and engine restored.
3. Part `fps:<engine>` for xtts/qwen-0.6b/qwen-1.7b: the same fixed multi-line dialog per engine; idle fps,
   mean fps, minimum fps (1000 / max frame ms) and 1%-low fps during generation plus GPU load; summary part
   `fps:compare` (table of the measured engines). Fails only on a freeze or missing measurements, never on
   a fps threshold. A throttled game (idle <= 20 fps) gives Skip, not Pass.
4. Scenario `alltalk-switch`: a stub AllTalk install (folder `alltalk_tts` under the E2E install root with
   `alltalk_environment\conda\condabin\conda.bat` and `script.py`, a tiny HTTP server on the AllTalk port that
   prints `Server Ready`) started through the real `IAlltalkInstanceService.StartInstance` + installer path;
   then `ITtsVoiceSyncService.SwitchEngine(EchokrauTTS)` -> AllTalk process tree gone, AllTalk port closed,
   judged right after the switch and before EchokrauTTS starts (an EK start would kill AllTalk anyway);
   then EchokrauTTS started and ready. The stub answers only `/api/ready`. VRAM is not judged (the stub uses no GPU). Stub and config restored.
5. Scenario `dialog-voice-dropdown`: the dropdown's rebuild decision moves into a pure helper
   (`DialogVoiceDropdown`) the controller uses; the scenario adds a voice (WAV copy + reload voices),
   removes it again, and changes the speaker's voice via the VCM edit path (`SaveCharacter`), and asserts
   the helper's options/selection after each step against the real `INpcDataService`.
6. AllTalk new install removed: no Install/Reinstall/"Install only custom data" in the Backend tab and the
   wizard; Local AllTalk without an existing install shows a localized hint pointing to EchokrauTTS;
   start/stop of an existing install, Remote AllTalk and engine switching stay. `IAlltalkInstanceService`
   loses `Install`/custom-data install; `RemoteUrlsData.AlltalkUrl` and its tests go. Changelog
   `v0.20.0.0` EN/DE, tester checklist items updated.
7. Run the new parts on the gaming PC and tick the release test plan items with run ids.

## Out of scope

- Manual items: listening verdicts (Qwen temperature, Y'shtola post-6.1), real mouse at HUD 100/150 %,
  slowed GPU under a second load, Linux, AMD, Docker workflow, installing the real release.
- The quest-bound `???` context-name check (`game-voice:disguise`, own session).
- The release itself, pushes, tags.
- `EchokrautLocalInstaller`: its AllTalk `install` mode stays (an ELI release would be needed; the plugin
  simply no longer calls it). `alltalkUrl` stays in `Echokraut/Resources/RemoteUrls.json` and the live
  file (old clients read it; removing the key is a later RemoteUrls cleanup).
- Rendering of the dropdown in the real Talk toolbar (stays with the tester checklist).

## Acceptance criteria

- [x] `latency:qwen-0.6b` and `latency:qwen-1.7b` exist; unit tests cover parsing `first=` (seconds,
      `n/a`, zero or two
      done lines fail), the median and the 1.0 s boundary (1.00 passes, 1.01 fails)
- [x] `options:pocket-language` exists; the override reaches `--language` (unit test on the start
      arguments); unit tests cover the fr judgement (key present / missing, wrong `language=` in the Mode
      line) and the ja refusal (blocked status, no start); the override never leaks (cleared in the part's
      `finally`, gone after a reload) and the Pocket layers come back after an interruption (mark)
- [x] `fps:<engine>` + `fps:compare` exist; `E2eFrameStats` carries min fps and 1%-low with unit tests
      (empty window, single frame, 100 frames with known slowest 1 %)
- [x] Scenario `alltalk-switch` exists; unit tests cover the judgement (process left, port open, EK not
      ready, port still open right after the switch) and the stub files (paths, port from `Alltalk.BaseUrl`,
      marker, no `/api/voices`); the stub folder and `Ready.txt` are removed and `Alltalk.LocalInstall`,
      `Alltalk.InstanceType`, `BackendSelection` restored on every path
- [x] `DialogVoiceDropdown` helper used by `DialogTalkController` (no duplicate logic left in the controller);
      unit tests: rebuild on speaker / revision / assigned voice change, assigned voice offered despite the
      filter, selection by key; scenario `dialog-voice-dropdown` exists
- [x] No code path starts an AllTalk install (`IAlltalkInstanceService.Install` gone, Backend-tab rows from
      `AlltalkLocalRows` with no install rows (unit-tested), wizard `StartInstall` on AllTalk only starts an
      existing install (unit-tested), localized hint DE/EN/FR/JA); changelog `v0.20.0.0` EN/DE and `Testing/checklist.json` updated
- [x] (partly, see note) Every new part red first in its unit test, then green; `VERIFY_LEVEL=quick node .claude/verify.js` green
- [x] E2E run(s) on the gaming PC (engines xtts, qwen-0.6b, qwen-1.7b, pocket; stage `scenarios`) report the
      new parts; the release test plan items (Qwen `first`, Pocket fr/ja, AllTalk -> EK switch, dialog
      dropdown, FPS per engine) carry the run id and are ticked where the part passed (the FPS item keeps
      its manual "feels choppy" verdict open; for Pocket only the fr fallback and the ja refusal are ticked,
      the real JA client text stays open)
- [x] Docs updated: `docs/claude/services/e2e-run.md` (or a split file), `docs/plans/ingame-e2e.md`
      coverage table, `docs/todo.md` item 4 removed, CLAUDE.md files where AllTalk install is mentioned

Notes on the ticks (2026-12-07): T2/T4/T5/T6 showed runtime red before the code; T1/T3 were red as compile
errors only; the T7 wiring tests were written after the wiring and shown to catch a broken wiring by mutation;
the FPS background-limit tests were not run red. `docs/todo.md` item 4 lives only as an uncommitted edit in
the main checkout and is removed there after the merge (user OK). E2E runs: 20261207-095006, 20261207-101601.

## Post-merge checks

- Remove item 4 from `docs/todo.md` in the main checkout and add the backlog item "wrapper console takes the
  foreground on every engine start" (user OK 2026-12-07).

- Full `node .claude/verify.js` on `main` once the session's work is done (no-CI rule of this repo).

## Open questions

None.
