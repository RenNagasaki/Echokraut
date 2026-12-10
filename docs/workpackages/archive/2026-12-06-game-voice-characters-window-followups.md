# Game-voice characters window: all speakers, first-tab overlap, unassigned token filter

Implementation plan: [2026-12-06-game-voice-characters-window-followups](../plans/2026-12-06-game-voice-characters-window-followups.md)

## Goal

The game-voice characters window shows every speaker that has a game voice, not only the 30 curated base entries
and own ones, so a user finds Alphinaud or Alisaie there and can take one over to edit it. Two defects of the detail
window found in the post-merge checks of plan 2026-12-05-game-voice-characters are fixed: labels of all six tabs
overlap on the first tab at the first open, and the token pick list buries the few unassigned tokens among hundreds
of assigned ones.

## Starting point

- `main` at cb4c2e7 (plan 2026-12-05-game-voice-characters merged as 1f3e594 plus the post-merge fixes).
- `NativeGameVoiceCharactersWindow` lists `IGameVoiceCharacterService.Current.Characters` only (base + own). Speakers
  that resolve automatically by their English name (about 670 voiced speakers per language, e.g. Alphinaud,
  Alisaie, Thancred) have no row; they still speak with the game voice (`GameVoiceResolutionSource.Automatic`).
- `NativeGameVoiceCharacterDetailWindow.OnSetup` builds all six tabs and calls `SelectTab(0)` at its end; at the
  first open the nodes of tabs 1-5 stay visible over tab 0 until the user switches tabs (developer report
  2026-12-06, "too many labels"). Root cause not confirmed yet.
- The Tokens tab pick list (`GameVoiceCharacterListView.FilterTokens` over `IGameVoiceCharacterLookup.GetTokensAsync`)
  shows every token of the language, assigned or not.

## Scope

1. Automatic speakers in the list window: a new lookup query returns the speakers that own tokens automatically
   (effective owner is an English full name: no explicit, derived, ignored or conflicting token) in the client
   language: owner key, readable English name, client-language name, tokens, clip count. The list window merges them
   into the character list with origin "automatic" (searchable like the characters). Only their "Take over" button acts:
   it creates an own character (display name = client name, name = English full name, plus the npc ids that carry
   only that English name), checks that the character resolves the same tokens and undoes it otherwise, then opens its
   detail; an already existing character with that name is opened instead. While the text index loads, when it fails
   and with the opt-in off the status line says so.
2. Detail window first open: only tab 0 is visible; red E2E check first, fix in the window.
3. Token pick list: by default only unassigned tokens (no explicit, derived or automatic owner, not ignored, no
   conflict); a checkbox "Show all tokens" lists every token with its owner as today. The filter is pure logic in
   `GameVoiceCharacterListView` with tests.
4. Loc keys DE/FR/JA, unit tests, E2E coverage, changelog v0.20.0.0 EN/DE, tester checklist, docs.

## Out of scope

- Editing an automatic speaker in place without taking it over (it has no entry to edit).
- Automatic speakers in other languages than the client language in the list.
- Data-driven suggestions, Echolines submission of local edits, unifying the character DB voice assignment across
  name variants (own plans).
- Any game audio: lookups stay on the text index, names and the character set (root CLAUDE.md hard constraint).

## Acceptance criteria

- [x] `IGameVoiceCharacterLookup` answers the automatic speakers of a language (empty with the opt-in off); tested on
      `GameVoiceReferenceService` with a token derived into a character, an explicit, an ignored and a conflicting token
      excluded, and an automatic one listed with its tokens and clip count.
- [x] The list window shows base, own and automatic rows in one sorted, searchable list; searching "alisaie" finds the
      automatic Alisaie row; "Take over" creates exactly one own character whose resolution keeps the same tokens
      (source NpcId or Name instead of Automatic: the take over carries the speaker's npc ids, which resolve first) and opens it; the automatic row is gone after the rebuild; a mismatch undoes
      the take-over. Pure merge/filter/row/take-over logic tested in `GameVoiceCharacterListViewTests`, the round trip
      in `GameVoiceReferenceServiceTests`.
- [x] A red E2E check proves the first-open overlap before the fix (unit test of the stage part against a fake window
      that leaves other tabs' texts visible) and passes in the game after it. If the probe cannot reproduce it, the
      developer decides how this criterion changes before work goes on.
- [x] Token pick list: default shows only unassigned tokens, the checkbox shows all; tested in
      `GameVoiceCharacterListViewTests` (assigned explicit/derived/automatic/ignored/conflict tokens hidden by default,
      shown with the checkbox, search applies to both).
- [x] Every new string through `Loc.S` with DE/FR/JA (`LocAssert.Translated` over `GameVoiceCharacterListView.Keys`).
- [x] E2E in the game: stages `game-voice` and `ui` green with the new parts (automatic list + take over, token filter,
      detail first tab); run ids noted in the plan.
- [x] Changelog v0.20.0.0 EN/DE entries, checklist items, `docs/claude/windows/game-voice-characters.md` and the E2E
      docs updated; `VERIFY_LEVEL=quick node .claude/verify.js` green.

## Post-merge checks

- One full `node .claude/verify.js` on `main` after the merge (no qualified CI in this repo).

## Open questions

None.
