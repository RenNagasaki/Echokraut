# Game-voice characters: user-maintainable figure mapping for the game-voice reference

Implementation plan: [2026-12-05-game-voice-characters](../plans/2026-12-05-game-voice-characters.md)

## Goal

The game-voice reference (root `CLAUDE.md` > hard constraint) must find ALL appearances of one
character: name changes (Yda -> Lyse), several names (Zenos / Zenos yae Galvus, Nanamo Ul Namo),
disguises ("???", "Hooded Figure" in a certain quest). Today a speaker token belongs to one English
name string and a per-client-name override can force one token; both are separate, the override has
no shared base, and voice-actor splits hang on a single name. The goal is ONE concept, the
**game-voice character** (a figure owning npc ids, names, tokens, context names and splits), with a
base maintained by the developer (embedded + remote copy on `main`) and per-user edits made in a
native window on top of it. The local edit format is shaped so a later Echolines submission (step 2,
separate plan) can send it unchanged.

## Starting point

- Unreleased feature: the game-voice reference is not in 0.19.3.2 (latest GitHub tag); `RemoteUrls.json`
  has no `gameVoiceAliasesUrl`/`gameVoiceActorSplitsUrl` yet. No old clients and no user data to migrate.
- `GameVoiceMappingService` layers `GameVoiceAliases.json` (token -> English `NpcName`/`NpcId`,
  `Disabled`) and `GameVoiceActorSplits.json` (splits per `npcName` + language) embedded < remote < local
  file. `GameVoiceSpeakerMap` resolves tokens to owners (alias first, else exact English name with
  ambiguity check, Estinien rule). `GameVoiceReferenceService.OwnedTokens` checks
  `Configuration.GameVoiceNpcOverrides["DE|name"]` first, then ids (live base id, character instances,
  exact client name) -> English names -> tokens. `SplitNameFor` finds a split under the token or an
  owner name. Maintenance: NPC edit window text field (override), Game Data Tools "Assign game voices"
  (local alias + repo export).
- The index is per token + epoch, so a mapping change needs no re-ranking (only token maps + LRU).
- `StoryContextResolver` already yields the quest (`StoryContext.QuestId`) and patch of a line.

## Scope

- Data model + file format `Resources/GameVoiceCharacters.json` (game-voice characters, generic names,
  ignored tokens) replacing both old resource files; one-time conversion of their content; names-only
  seed characters for Yda/Lyse, Zenos, Nanamo (tokens via exact name matching, verified in game).
- Local edits `<pluginConfigDir>/game_voice_character_edits.json`: per-character deltas (the future
  Echolines payload), changed only by folding `GameVoiceCharacterOp`s.
- Layers embedded < remote (`RemoteUrlsData.GameVoiceCharactersUrl`, replaces the two old keys) < local
  edits; origins (base / own / base removed / superseded by base); reset to base; drop own copy.
- Resolution: stricter id collection (live base id; name-expanded ids only for a unique name; generic
  names never), then npc id > name > context name (quest ids and/or patch range) > automatic; a conflict
  at any step = no game voice; a character's tokens = explicit + derived from its ids and names (all client
  languages); splits per character.
- Validation of explicit data (pure) and derived token ownership (per language index); conflicting items
  give no game voice and are shown.
- UI: new native windows (list + detail with inline pick lists), entry in the game-voice section of the
  Voices tab, NPC edit window shows the resolution and opens/creates the game-voice character (override
  field removed), Game Data Tools assignment and repo export on characters. Opt-in off: editable, token
  parts show a hint.
- Removal of `GameVoiceMappingService`, `GameVoiceAliasFile`, `GameVoiceAliasMerge`,
  `GameVoiceNpcOverride`, `Configuration.GameVoiceNpcOverrides` and the old resources/URL keys.
- E2E (edits backup/restore, disguise check) + self-test (merged set), localization DE/EN/FR/JA,
  changelog v0.20.0.0, tester checklist, docs.

## Out of scope

- Echolines submission of local edits, server aggregation and review (step 2, own plan).
- Data-driven suggestions (quest co-occurrence, shared names) and any seed script.
- Unifying Echokraut's own character DB / TTS voice assignment across name variants (own plan; the
  model here is reusable for it).
- Playing or exporting game clips in the UI (hard constraint): pick lists show sample TEXTS only.
- Adding `gameVoiceCharactersUrl` to `RemoteUrls.json` (live from `main`; only after the plugin release).
- Migration of developer test data (old local `game_voice_aliases.json`, `GameVoiceNpcOverrides`): ignored with a log note; the feature was never released.

## Acceptance criteria

- [x] `Resources/GameVoiceCharacters.json` is the only embedded mapping resource; the T2 conversion check lists every token, npc id, disabled entry and split of the old files and where it landed (empty categories stated); the old files, csproj lines and the two old `RemoteUrlsData` keys are gone.
- [x] Unit tests: speaker "Yda" (EN and DE) receives the token auto-owned by "Lyse" when both names are in one game-voice character; a DE-only name owns tokens through its npc id.
- [x] Unit tests: two "???" speakers with different `NpcBaseId`, a character owning one id -> only that speaker resolves; `???` as a plain name is refused (`GenericName`).
- [x] Unit tests: a context name matches a `LineQuest`/`LineQuestNotAccepted` quest id or a patch range; no context, another quest or `AcceptedMainScenario` -> no game voice.
- [x] Unit tests: a split on a character applies to all its tokens; changing it leaves `game_voice_index` rows of other tokens unchanged; a mapping change leaves all rows unchanged.
- [x] Unit tests: every validator kind, derived `TokenInTwo`, multi-hit at each step and conflict without fall-through yield no game voice.
- [x] Unit tests: explicit beats derived (moving a derived token works without conflict); a DE speaker without live id but with several same-named rows resolves; a plain name with several English names owns no tokens; a context-only own character is applied.
- [x] Unit tests: fold idempotence (`updatedUtc` only on change), move from a base character, create-id collision, lifecycle rules (delete, reset refused on own, `BaseRemoved`, `SupersededByBase`).
- [x] Service tests on a temp dir: embedded < remote < local, unsupported remote version -> embedded, restart keeps edits, corrupt edits file -> backup + working service, atomic save.
- [x] Explicit tokens are covered in the unmatched report and in sampling (test).
- [x] The windows are implemented as specified (list, search, new, export + drop own copies, ignored tokens, generic names; detail with all sections, inline pick lists, effective tokens, origins, reset, delete, conflicts), registered per `Echokraut/Windows/CLAUDE.md` (owned/top-level lists, ids, sweepable), reachable from the Voices tab game-voice section, the NPC edit window and Game Data Tools; the NPC edit window has no free-text override; pure list logic unit-tested.
- [x] No new UI or lookup code decodes or plays game audio (grep in the audit); with the opt-in off `GetTokensAsync`/`TokensOfCharacterAsync`/`ResolveAsync` return empty/`Unavailable` while `SearchNpcs`/`NpcIdsForName` keep working (test).
- [x] The T4 grep over removed names is empty.
- [x] Every new user-facing string is in `Loc` with DE/FR/JA (`LocAssert` tests); keys only used by removed code are gone.
- [x] E2E game-voice stage: edits file snapshot/restore (unit-tested incl. failure and `CleanupStage`), disguise context-name check, rewritten NPC edit parts, both windows in the UI sweep; self-test check over the merged set (unit-tested). In-game runs are post-merge checks.
- [x] Changelog v0.20.0.0 EN/DE, `Testing/checklist.json` (retired `gv-npc-override`, new items) and the docs listed in the plan are updated.
- [x] Green `VERIFY_LEVEL=quick node .claude/verify.js` on the final plan tree.

## Post-merge checks

- Developer in game via E2E stages `gamevoice` and `ui` (never by hand on the live installation): windows open and sweep, the seed characters resolve (Yda and Lyse lines share tokens; list the auto tokens per seed), the disguise check passes, the Voices tab game-voice section still shows its last controls, export writes the new format.
- After the plugin release that contains this: add `gameVoiceCharactersUrl` to `RemoteUrls.json` on `main` (release step; old clients ignore the key).

## Open questions

None. Decided 2026-12-05 by the developer: a game-voice character - from the base or maintained by the
user - defines "the same NPC" for the hard constraint, including context names for disguises and tokens
a user assigns by hand. The root `CLAUDE.md` paragraph and the `gv-same-npc` checklist hint are reworded
accordingly (main session after wave 3).
