# Plugin survives repeated reloads: guarded game hooks, wrapper stop in every state

Implementation plan: [2026-12-04-reload-robustness](../plans/2026-12-04-reload-robustness.md)

## Goal

The plugin must keep loading after any number of reloads in one game session (user rule 2026-12-04: no
game restarts for tests; reload failures are plugin bugs). Two defects break that today:
1. Game hooks: `SoundHelper` and `AddonBubbleHelper` create their hooks in the constructor without any
   guard (`AddonBubbleHelper` even uses the throwing `ScanText`). Observed: each reload leaves a disabled hook
   layer behind (the hook's dispose only disables it); after enough reloads `HookFromAddress`
   throws `Reloaded.Memory.Buffers.BufferAllocationException` and the whole plugin fails to load.
2. Local wrapper: a stop while the wrapper is still starting (model download, port not bound,
   `/shutdown` unanswered) can leave the wrapper tree alive until the game exits; it holds
   `bootstrap.lock` and VRAM, and the next start or install on that root collides with it.
Terms: "installer process" = the `EchokrautLocalInstaller.exe` the plugin starts (`IWrapperProcess`);
"wrapper tree" = `uv.exe` + bootstrap interpreter + server interpreter(s) + all their descendants.

## Starting point

- Hooks: `SoundHelper.cs` (LoadSoundFile, PlaySpecificSound; `TryScanText`, unguarded `HookFromAddress` +
  `Enable`), `AddonBubbleHelper.cs` (OpenChatBubble; `ScanText`, unguarded). An exception propagates out of
  the constructor and the plugin load fails. Number of reloads until exhaustion: to be measured from the
  dalamud.log of 2026-12-04 (step D1).
- Wrapper stop: `EchokrauTtsInstanceService.StopInstance` posts `/shutdown` to the local port, then
  `IWrapperProcess.Kill()` = `Process.Kill(entireProcessTree: true)` on the installer process. It returns
  early when no process is tracked. `RunInstance` reads `_stopGeneration` at its start but does not check it
  again before `StartTracked`, so a stop during `EnsureInstaller` / test-zip extraction still lets the launch
  thread start an installer afterwards (also after the plugin unloaded) - a likely cause of the orphan.
- Installer: owns the wrapper as `InstanceProcess` (`uv.exe run ... bootstrap.py`), kills it in its own
  `StopInstance` (on `ProcessExit` and on `shutdown` over the global named pipe `EchokrautLocalInstaller`;
  there `CancelOutputRead` runs before `Kill(true)` in the same try, so an exception there skips the kill).
- Wrapper (`../echokrautts`, released versions included): `bootstrap.lock` held for the bootstrap's
  lifetime; a new bootstrap takes over (terminates the holder, whose kill-on-close job takes its children)
  and then stops stale processes whose image lies under `.venv*`/`.uv` plus descendants
  (`wrapper/src/instance.py` `stale_processes`). The
  server's parent-pid watchdog starts only after the engine is ready. These guards act only when a new
  bootstrap starts; they did not help in run 20261204-195410, where first-time failed while emptying the
  root before any start ("bootstrap.lock is being used by another process"). Survivors there: uv ->
  venv launcher -> bootstrap interpreter (image under `%APPDATA%\uv\python`) -> omnivoice backend; parent
  installer gone. The interpreters' images lie OUTSIDE the root; only their command lines and ancestry
  point into it.

## Scope

- An injected hook factory (`IGameHookFactory` -> `IGameHook<T>` adapter over Dalamud's `Hook<T>`) that never
  throws: signature via `TryScanText`; the hook object is handed to the caller before `Enable`, so a detour
  never runs with a null field; `Enable` throwing disposes the hook. Failures are logged and recorded per
  hook name.
- `IGameHookStatus` (records `GameHookState(Name, Active, Reason)`, one entry per hook name, last write
  wins) and the self-test check `game-hooks`, first in `SelfTestCatalog.Build` (runs without login).
- Graceful degradation, stated honestly: a failed `SoundHelper` hook means voiced lines are not detected
  (TTS may play over the game voice); a failed `OpenChatBubble` hook means no bubble TTS. The `game-hooks`
  Fail message ends with "a game restart restores them".
- E2E: `ChecksStage` reports `game-hooks` as its own part; its Fail fails the stage unless the reason is the
  hook-exhaustion exception (the run reloads on purpose), so dependent stages keep running.
- Wrapper stop in every state:
  1. launch: the stop generation is captured synchronously in the caller of `Task.Run` (not inside the
     task) and passed in; it is re-checked before and right after `StartTracked` - a stop seen after the
     start kills the just-started installer process and sweeps; a stopped launch never leaves one running;
  2. ownership marker `<root>\EchokrautLocalInstaller\wrapper-owner.json` (installer pid + start time),
     written at launch, deleted after a clean stop: the untracked-stop sweep and the pre-start sweep run only
     when the marker exists (a wrapper of an earlier plugin load); a wrapper the user started by hand
     without the plugin, Remote and AllTalk users are never swept;
  3. `StopInstance`: `/shutdown` (budget 500 ms) -> graceful installer stop over the pipe ONLY when
     `GetNamedPipeServerProcessId` equals the pid of our installer process (connect 200 ms, wait for exit
     up to 1 s on the taken reference, tolerating concurrent dispose by the launch thread) -> `Kill()` ->
     sweep (budget 1 s). Whole stop <= 3 s; it runs on the framework thread at unload, measured by the E2E
     frame monitor around the reloads;
  4. sweep (Windows only, `IWrapperProcessSweeper`, P/Invoke Toolhelp snapshot + `QueryFullProcessImageName`
     + `NtQueryInformationProcess` command line, no new dependency): root must be absolute and non-empty;
     selects (a) processes whose image lies under `<root>\echokrautts\` or `<root>\EchokrautLocalInstaller\`
     (path-boundary match, case-insensitive), (b) `uv.exe`/`python*.exe` whose command line references
     `<root>\echokrautts\`, and all descendants of (a)/(b) (child start time >= parent start time); never
     the current process or its ancestors, never anything under or referencing `.venv-test`; kills and
     waits for exit within the budget; access-denied/exited entries logged at Debug, kill failures at
     Warning. Deliberately wider than the wrapper's `stale_processes` (image only), because the
     interpreters run from the uv python folder outside the root;
  5. pre-start sweep before `RunInstance`, `RunCustomDataInstall` and `ExtractTestZip` (marker present).
     A stop during a custom data install aborts it; the status says so (no half-copy cleanup).
- Under Wine: the pipe stop also runs (the installer then writes the stop file at once instead of the
  heartbeat timing out); the sweep is skipped (native Linux processes are not in the Wine process list -
  verified with one measurement or the Wine docs before relying on it); a failing
  `GetNamedPipeServerProcessId` = unknown pid = no pipe stop.
- Installer: split `CancelOutputRead`/`Kill(true)` so the kill always runs. This rides on the next installer
  version (ELI-1.3.5.0, own release later); the plugin-side fix does not depend on it.
- Diagnosis on the gaming PC, E2E root only (D1 hook N from the log, D2 reproduce the orphan), result in
  the docs. If D2 cannot reproduce, record that and rely on the race fix + sweep.

## Out of scope

- Wrapper repo (`../echokrautts`): parent-pid watchdog before the engine load (backlog follow-up).
- Avoiding Dalamud's hook stacking itself (Dalamud behaviour; the plugin degrades instead).
- AllTalk instance handling; a second game client on the same root (documented: the pre-start sweep of
  client B ends client A's wrapper - same port anyway).

## Acceptance criteria

- [x] Tests with a fake `IGameHookFactory` / throwing adapter: `SoundHelper` and `AddonBubbleHelper` construct
      without throwing; status lists both SoundHelper hooks exactly (`LoadSoundFile` Active,
      `PlaySpecificSound` Failed with the exception text when only that one throws); a missing signature
      gives Failed "signature not found"; `Enable` throwing disposes the hook (asserted on the fake).
- [x] Factory unit test: the adapter is returned to the caller before `Enable` is called (order observed on
      the fake), so no detour can see an unassigned field.
- [x] Self-test check `game-hooks`: Pass "All N game hooks active", Fail lists `name: reason` per failed hook;
      check name localized via `Loc.S` (EN/DE/FR/JA, `LocAssert.Translated`), messages English like every
      other check (`rules/localization.md`: interpolated format strings).
- [x] Sweeper tests (fake process list with ids, parents, start times, images, command lines): selects a
      process with image under the root, a process with only its command line under the root, and their
      descendants incl. one with an image under `%APPDATA%\uv\python`; does not select `E:\EkE2E2\...`, the game,
      the current process or its ancestors, a reused pid (child older than parent), `.venv-test`; root
      `""` or relative -> nothing selected and a Warning; root `E:\` works (`E:\echokrautts\`); `uv.exe`
      with the root in its command line selected, `notepad.exe` with it not; a throwing kill is logged and the rest is
      still killed; non-Windows -> nothing listed.
- [x] Instance service tests: stop during `EnsureInstaller` -> no installer process started afterwards;
      stop between `Task.Run` and the task's first line -> no installer process; stop right after
      `StartTracked` -> process killed; no marker -> no sweep on untracked stop/pre-start;
      stop while starting -> pipe stop only when the server pid matches (mismatch and lookup failure ->
      no pipe write), kill when still alive, sweep for the root; stop with nothing tracked -> sweep runs;
      pre-start sweep before `RunInstance`, `RunCustomDataInstall` and `ExtractTestZip`; stop bounded by an
      injected `TimeProvider`, no real sleeps; concurrent dispose of the process during the wait does not throw.
- [x] Installer: `StopInstance` kills even when `CancelOutputRead` throws (test in
      `EchokrautLocalInstaller.Tests`).
- [x] D1 (hook N from the log) and D2 (orphan reproduction or "not reproducible") recorded in
      `docs/claude/services/echokrautts-install.md` resp. the hook docs.
- [x] E2E twice in a row on the gaming PC (`--keep-models`, stages through `ui` incl. `ui:changelog`,
      `--restore`): first-time of the second run passes on the root of the first, the plugin loaded in
      every reload (no load failure in dalamud.log), and `tools/e2e/orphans.sh` (new: lists processes
      whose image or command line references the E2E root, plus descendants) reports none after each run.
      `game-hooks`: Pass on the first load of the session; after the runs Pass or Fail naming the exhaustion
      exception, never a load failure.
- [x] Changelog v0.19.3.3 EN/DE bullets (no "any number of reloads" promise); docs, self-test plan and
      `Testing/checklist.json` item updated; green `VERIFY_LEVEL=quick node .claude/verify.js`.

## Post-merge checks

- Full verify run on main (no qualified CI) when the session's work on main is done.

## Open questions

None.

