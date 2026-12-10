# Game-voice characters windows

Model, resolution and service: `docs/claude/services/game-voice-and-packages.md` > "Same NPC = one
game-voice character". Plan: `docs/plans/archive/2026-12-05-game-voice-characters.md`.

## Rules
- Every change is ONE `IGameVoiceCharacterService.Apply(op)` in `Task.Run`; a refused op shows
  `GameVoiceCharacterListView.OpErrorText(error)` in the status line. `Changed` only sets a flag,
  `OnUpdate` rebuilds from `Current` (the remote base can arrive while a window is open).
- **No game audio** anywhere here (root `CLAUDE.md` hard constraint): token pick lists show clip
  counts and sample TEXTS (`GetTokensAsync`), never playback.
- Opt-in off: everything stays editable; effective tokens and the token pick list show "Turn on the
  game-voice reference first (Voices tab)."; the NPC edit line says off.
- UI wording: "game voice character" / "Spielstimmen-Figur" / "personnage a voix du jeu" /
  "ゲームボイスキャラクター" - never a bare "character" (collides with the NPC character DB).
- Pure logic (filter, labels, op error texts, NPC edit plan) lives in
  `Helper/Functional/GameVoice/GameVoiceCharacterListView.cs` with tests; `Keys` lists every Loc key
  for `LocAssert.Translated`.
- The detail window class is `unsafe`: async lookups run as `GetAwaiter().GetResult()` inside `Task.Run`.

## List window `NativeGameVoiceCharactersWindow` (`EKGameVoiceCharacters`, top level)
- Opened from the Voices tab game-voice section ("Game voice characters..." button in the toggle row,
  passed via the `NativeConfigWindow` constructor; NOT inside `_gvPanel`, whose last controls vanish
  with one more control) and from Game Data Tools' assign section.
- Search (debounced, `VcmTreeView.SearchDelay`, injectable `TimeProvider`) over display name, id,
  names, tokens; New (Create op, opens the detail); Export for the repo (harvest dir,
  `GameVoiceReferenceService.CharacterRepoExportFile`), then `OwnCharactersCoveredBy` -> confirm
  "drop own copies" (default Keep; `ConfirmWindow` is in `OwnedWindows()`).
- Recycled lists: characters (incl. hidden and superseded; row = name, token count, origin,
  conflict/warning marker) merged with the automatic speakers (`GetAutomaticSpeakersAsync` of the client
  language, loaded off the frame thread on open, on `SpeakerMapsChanged` and when `IsAvailable` flips;
  rows from `GameVoiceCharacterListView.CharacterRows`, tag `GameVoiceCharacterRowTag.Character|Automatic`),
  ignored tokens (Remove = `UnignoreToken`), generic names (add/remove).
- Automatic rows act only through their "Take over" button (`TakeOverPlan`: an existing character with the
  name opens, several show the search, a generic name is refused; else `GameVoiceCharacterCreation.Apply`
  with display name = client name, name = English name, ids carrying only that English name). Afterwards
  `TokensOfCharacterAsync` must equal the speaker's tokens, else the character is deleted again
  ("The game voice changed while taking over: undone."). One take-over per owner at a time. A text click
  on an automatic row does nothing; `detail:characters:open-first` opens the first CHARACTER row.
- Status line: an op/export result while non-empty, else the automatic state (opt-in hint, loading,
  load failed).
- `ShowSearch(text)`: opens pre-filtered (NPC edit conflict case).
- E2E: steps `list:characters|ignored-tokens|generic-names:end|start`, `detail:characters:open-first`;
  `Type("search")`; actions `action:gvc-export`, `action:gvc-open:<id>`, `action:gvc-take-over:<owner>`.

## Detail window `NativeGameVoiceCharacterDetailWindow` (`EKGameVoiceCharacterDetail`)
- Opened only via `OpenGameVoiceCharacter(id)`; `ShowCharacter(id)` stores the id, `OnUpdate` fills.
- Tabs (TabBarNode, lists of hidden tabs are hidden with the collision fix):
  Character (display name, comment, disabled, Reset to base / Delete / Hide / Drop own copy - each
  enabled only when it applies and re-checked in the handler, conflicts, effective tokens),
  NPC ids (`SearchNpcs` pick list), Names (marks: generic, conflict, owns no tokens, ambiguous),
  Tokens (pick list: Assign = `AddToken` move, "No game voice" = `IgnoreToken`, text opens samples in
  `NativeTextViewWindow`; only unassigned tokens (`GameVoiceCharacterListView.IsUnassigned`) unless the
  checkbox "Show all tokens" is ticked, reset per subject; an empty filtered list names the hidden assigned
  matches), Context names (language dropdown, quest ids, from / until-before patch,
  "Use the current quest" only for `LastLineContext` source `LineQuest`/`LineQuestNotAccepted`),
  Splits (per DE/EN/FR/JA: Set, No split = empty `SetSplit`, Back to base = `ClearSplit`).
- Tab visibility: `ApplyTabVisibility()` runs in `ShowTab` AND after every text update (`ApplyLookups`): setting the
  text of a hidden, so far empty KTK `TextNode` shows it again in the game (the effective-token and split labels of
  other tabs overlapped tab 0 at the first open with the opt-in on, run 20261206-024010).
- E2E: steps `tab:*`, `list:npc-ids|npc-pick|names|tokens|token-pick|context-names:end|start`,
  `text:token-pick:open-first`, `dropdown:context-language:open|close`; controls
  `Pick("context-language")`, `Type("npc-search")`, `Type("token-search")`; action
  `action:gvc-token-show-all:on|off`.

## NPC edit window
- The free-text override is gone. Line "Game voice: ..." from `ResolveAsync` (speaker = the DB
  character, `NpcBaseId` 0, its instance ids; off the frame thread, re-resolved on `Changed`).
- Button (`action:npc-edit-game-voice`) follows `GameVoiceCharacterListView.PlanNpcEdit`: open the
  resolved character (or the single active one with that name); conflict -> list window searching the
  name; non-generic name -> Create + AddName + AddNpcId only when all instance ids share one English
  name; generic name -> no ids, only a context name with the quest of `LastLineContext`
  (display name "??? #<quest>"), else the button reads "Speak a line of this NPC first" and creates nothing.
