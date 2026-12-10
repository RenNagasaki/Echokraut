using System;
using System.Collections.Generic;
using Echokraut.DataClasses;

namespace Echokraut.Services;

/// <summary>
/// Owns the game-voice characters: base (remote copy if it parsed and is supported, else embedded)
/// plus the local edits file <c>game_voice_character_edits.json</c>. Every change goes through
/// <see cref="Apply"/>, which folds the op into the edits and saves them atomically.
/// </summary>
public interface IGameVoiceCharacterService
{
    /// <summary>Merged and validated snapshot; immutable, replaced as a whole on every change.</summary>
    GameVoiceCharacterSet Current { get; }

    /// <summary>Raised after <see cref="Current"/> was replaced. May fire on any thread.</summary>
    event Action? Changed;

    /// <summary>
    /// Folds <paramref name="op"/> into the latest edits (serialized under one lock), saves the edits
    /// atomically when they changed and raises <see cref="Changed"/>. A refused op changes nothing.
    /// </summary>
    GameVoiceCharacterOpResult Apply(GameVoiceCharacterOp op);

    /// <summary>
    /// Drops the local delta of a base (or base-removed) character. Refused with
    /// <see cref="GameVoiceCharacterOpError.ResetOwnCharacter"/> for an own character.
    /// </summary>
    GameVoiceCharacterOpResult ResetToBase(string characterId);

    /// <summary>
    /// Reads the edits file again (after something outside the service replaced it, e.g. the E2E run
    /// putting its snapshot back), rebuilds <see cref="Current"/> and raises <see cref="Changed"/>.
    /// A missing file means no local edits.
    /// </summary>
    void ReloadEdits();

    /// <summary>
    /// Writes the merged set in base format to <paramref name="path"/>, sorted; the <c>u-</c> prefix is
    /// stripped from an id unless that id exists in the base. Returns what was written.
    /// </summary>
    GameVoiceCharacterFile ExportForRepo(string path);

    /// <summary>Ids of own characters whose data <paramref name="exported"/> fully contains ("drop own copies").</summary>
    IReadOnlyList<string> OwnCharactersCoveredBy(GameVoiceCharacterFile exported);
}
