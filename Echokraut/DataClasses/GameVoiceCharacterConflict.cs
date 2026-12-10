using System.Collections.Generic;
using System.Linq;

namespace Echokraut.DataClasses;

/// <summary>Problems in the explicit (and, for tokens, derived) data of the game-voice characters.</summary>
public enum GameVoiceCharacterConflictKind
{
    /// <summary>One token in more than one character (explicit, or derived for the reference service).</summary>
    TokenInTwo,
    NpcIdInTwo,
    NameInTwo,
    /// <summary>A generic name (<c>???</c>) used as a plain name.</summary>
    GenericName,
    ContextNameWithoutCondition,
    /// <summary>Two characters, same normalized context name, overlapping language and condition.</summary>
    ContextNameOverlap,
    /// <summary>No npc id, name, token or context name. Warning only.</summary>
    EmptyCharacter,
}

/// <summary>One item hit by a finding: the character and its item key.</summary>
/// <param name="ItemKey">Normalized token / npc id as text / normalized name / context <c>MatchKey()</c>; empty for a whole character.</param>
public sealed record GameVoiceCharacterConflictItem(string CharacterId, string ItemKey);

/// <summary>
/// One validation finding. Error-level findings make every listed item unusable for its character.
/// </summary>
/// <param name="Value">What the finding is about, for display: token, npc id, normalized name; empty for <see cref="GameVoiceCharacterConflictKind.EmptyCharacter"/>.</param>
public sealed record GameVoiceCharacterConflict(GameVoiceCharacterConflictKind Kind, IReadOnlyList<GameVoiceCharacterConflictItem> Items, string Value)
{
    public bool IsWarning => Kind == GameVoiceCharacterConflictKind.EmptyCharacter;

    public IReadOnlyList<string> CharacterIds => Items.Select(i => i.CharacterId).Distinct().ToList();
}
