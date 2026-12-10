# OmniVoice engine support with diffusion steps option

Implementation plan: [2026-12-03-omnivoice-steps](../plans/2026-12-03-omnivoice-steps.md)

## Goal

The EchokrauTTS wrapper gained the engine `omnivoice` (wrapper 0.0.3.0, echokrautts `258592e`, not yet
tagged). Its quality/speed trade-off is the number of diffusion steps, a wrapper START option
(`--omnivoice-steps <n>`, env `F5W_OMNIVOICE_STEPS`, valid 4..64, default 16), not a separate engine.
The plugin must offer the engine, let the user pick 8 / 16 / 32 steps, start the wrapper with that
value, restart (never reinstall) on a change, and show which value the running wrapper actually uses.

Measured by the wrapper session (RTX 5090 under game load, German): 16 steps first audio ~2.2 s,
WER 0.9 %; 8 steps ~1.2 s, WER 2.7 % (one short line lost words); 32 steps ~4.3 s. No streaming inside
a line. The reference transcript must match the clip; an empty transcript gives HTTP 422 with the
localized message of key `omnivoice.no_ref_text` as FastAPI `detail`.

## Starting point

- Engine list: `ITtsEngineCatalogService` reads `engines.json` at the wrapper tag
  `RemoteUrls.echokrauTtsVersion` (now `0.0.2.0`), fallback default branch, then the embedded
  `Echokraut/Resources/Engines.json` (no `omnivoice` yet). `minVersion` gating hides/greys an engine the
  installed wrapper cannot run, so `omnivoice` (minVersion `0.0.3.0`) stays unselectable until that release.
- Engine options follow an established pattern (Pocket: `EchokrauTtsData.PocketLayers/PocketDecodeSteps`,
  `*Arg` properties, `Set*` on `IEchokrauTtsInstanceService` = persist + `RestartLocalIfRunning`,
  positional installer args, `EngineOptionScope` group, dropdowns in `NativeEchokrauTtsBuilder`).
- The plugin never starts the wrapper itself: it always runs `EchokrautLocalInstaller` (modes
  `echokrautts`/`updateechokrautts`, positional args up to `[12]` = responseCacheMinutes; custom-data
  mode `installcustomdataek` up to `[14]`). The installer turns them into bootstrap arguments in
  `EchokrauTtsServeArgs.BootstrapArguments` (Windows direct bootstrap and Wine/Linux script share it).
  ELI-1.3.3.0 is already tagged, so an installer change ships as ELI-1.3.4.0.
- `/health` is parsed into `EchokrauTtsHealthResponse`; no UI shows health fields today.
- `/tts` errors without an inline reference end in `EnsureSuccessStatusCode` -> generic exception log;
  the wrapper's `detail` text is lost. With an inline reference a non-success already falls back to the
  voice pack.
- Plugin `<Version>` 0.19.3.3 is unreleased; its changelog files collect this work.

## Scope

1. Config `EchokrauTtsData.OmniVoiceSteps` (8 / 16 / 32, default 16, unknown -> 16) + invariant `*Arg`.
2. `IEchokrauTtsInstanceService.SetOmniVoiceSteps(int)`: persist; restart a running local instance when
   the installed installer forwards the value (>= 1.3.4.0), otherwise persist only.
3. Plugin passes the value to the installer in both arg lists (serve/update and custom-data); the
   installer forwards it as `--omnivoice-steps` in `BootstrapArguments`; installer version 1.3.4.0.
4. Status: after the local instance is ready the plugin reads the local `/health` `omnivoice_steps`
   (with retries, guarded against a stop) as `ActiveOmniVoiceSteps`; the UI shows the active value and
   explains a mismatch with the selection.
5. UI: a dropdown 8 / 16 (recommended) / 32 with short descriptions (user decision 2026-12-03: dropdown
   like the Pocket options instead of radio buttons, whose fixed label width clips the texts) plus the
   status line, shown only while engine `omnivoice` is selected (Backend tab and wizard, shared builder).
6. Localization of every new string in DE/FR/JA, including the catalog descriptions of `omnivoice` and
   the changed `qwen-0.6b` text.
7. Embedded `Resources/Engines.json` = the wrapper's current `engines.json` plus the plugin-only Pocket
   `languages` list (version stays 1). The shipped-catalog test accepts engines that are gated by
   `minVersion` and hidden in the wizard (user decision 2026-12-03).
8. A refused `/tts` (e.g. 422 `omnivoice.no_ref_text`) logs the wrapper's `detail` text at Warning in both
   the inline-reference and the voice-pack branch and skips/falls back cleanly.
9. E2E: engine stage part `options:omnivoice-steps` (switch, restart without download, health value),
   UI stage knows the OmniVoice option group.
10. Release test plan (OmniVoice ships with plugin 0.19.3.3, user decision 2026-12-03), tester checklist,
    changelog v0.19.3.3 EN/DE, CLAUDE.md/domain docs.

## Out of scope

- Any wrapper change, tagging or pushing the wrapper or the installer, bumping `RemoteUrls.json`
  (`echokrauTtsVersion`, `installerVersion`/`installerUrl`): release steps for the developer.
- Steps values other than 8/16/32 in the UI (the wrapper accepts 4..64; config values outside the
  three fall back to 16).
- Other engines and their options; the Remote mode (a remote server's start options belong to its operator).
- Streaming inside a line for OmniVoice (the wrapper does not offer it).

## Acceptance criteria

- [x] `EchokrauTtsData.OmniVoiceSteps` defaults to 16; `OmniVoiceStepsArg` gives `"16"` by default, `"8"`/`"32"` for 8/32 and `"16"` for any other stored value (unit tests).
- [x] Both installer arg lists built by `EchokrauTtsInstanceService` carry the value at serve/update `[13]` and custom-data `[15]` (tests on the started `ProcessStartInfo`).
- [x] `EchokrauTtsServeArgs` parses the new slot in both modes; `BootstrapArguments` contains `--omnivoice-steps <n>` when set and omits it for a missing/blank slot; `Describe()` has ` | omnivoiceSteps=<v> | `; installer version is 1.3.4.0 (unit tests).
- [x] `SetOmniVoiceSteps` persists a valid value, restarts a running instance only when the installed or the remote installer is >= 1.3.4.0, ignores invalid and unchanged values (unit tests).
- [x] `ActiveOmniVoiceSteps` holds the local `/health` `omnivoice_steps` after ready (retries; null when missing or failing), stays null when a stop overtakes the probe, and is null after a stop (unit tests with fake handler and `FakeTimeProvider`).
- [x] `OmniVoiceStepsText` gives the options, the running text, the mismatch text and `""` when not running/unknown; `InstallerPassesSteps` decides by version (unit tests).
- [x] The OmniVoice dropdown and status line belong to `EngineOptionGroup.OmniVoice` (only for engine `omnivoice`), the status line is shown only with a non-empty text and `LayoutKey` re-flows on that change (unit tests on `EngineOptionScope` and the builder's static status/layout helpers; in-game look is a release-test-plan item).
- [x] `OmniVoiceTexts_AreTranslated` covers every new key plus the `omnivoice` and new `qwen-0.6b` catalog descriptions in DE/FR/JA via `LocAssert.Translated`.
- [x] Embedded `Resources/Engines.json` matches the wrapper file at `258592e` field by field (version 1, `omnivoice` first) and keeps Pocket's `languages`; Pocket-language tests, best-first order test and the reworded shipped-catalog test pass.
- [x] `DescribeRefusal` is tested (string detail, array detail, non-JSON, length cap) and used in both `/tts` non-success branches (Warning for 4xx, Error for 5xx).
- [x] E2E part `options:omnivoice-steps` (targets around the original, skips, mark restore, `omnivoice` in the default engine list) and the UI-stage group check exist with unit tests.
- [x] Release test plan (header Plugin 0.19.3.3 / ELI-1.3.4.0 / EchokrauTTS 0.0.3.0) has the OmniVoice section with the four mixed-state rows and the release order; `Testing/checklist.json` and changelog v0.19.3.3 EN/DE describe the feature.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final plan tree.

## Post-merge checks

- `main` builds and tests green after the squash merge (quick verify on `main`).
- Release order for the developer (not part of this plan): wrapper 0.0.3.0 tag -> ELI-1.3.4.0 release ->
  `RemoteUrls.json` (`echokrauTtsVersion`, `installerVersion`, `installerUrl`) in ONE push, GitHub mirror
  included. Until then OmniVoice is listed as "from wrapper version 0.0.3.0" and a steps change is only
  persisted (ELI-1.3.3.0 does not forward it; wrapper default 16).

## Open questions

None. Decided 2026-12-03 by the developer: OmniVoice ships with plugin 0.19.3.3; the shipped-catalog
test accepts minVersion-gated engines; the steps choice is a dropdown, not radio buttons.
