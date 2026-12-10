using System.Collections.Generic;

namespace Echokraut.DataClasses;

/// <summary>Kinds of change a user can make to the game-voice characters.</summary>
public enum GameVoiceCharacterOpKind
{
    Create,
    Delete,
    SetDisplayName,
    SetDisabled,
    SetComment,
    AddToken,
    RemoveToken,
    AddNpcId,
    RemoveNpcId,
    AddName,
    RemoveName,
    AddContextName,
    RemoveContextName,
    /// <summary>Language + patches; empty patches = no split for that language.</summary>
    SetSplit,
    /// <summary>Back to the base split for that language.</summary>
    ClearSplit,
    IgnoreToken,
    UnignoreToken,
    AddGenericName,
    RemoveGenericName,
}

/// <summary>
/// One change to the game-voice characters. Build it with the factory methods; only the fields of
/// its <see cref="Kind"/> are read.
/// </summary>
public sealed record GameVoiceCharacterOp(
    GameVoiceCharacterOpKind Kind,
    string CharacterId = "",
    string? Text = null,
    uint NpcId = 0,
    bool Flag = false,
    GameVoiceCharacterContextName? ContextName = null,
    string? Language = null,
    IReadOnlyList<string>? Patches = null)
{
    public static GameVoiceCharacterOp Create(string displayName) => new(GameVoiceCharacterOpKind.Create, Text: displayName);
    public static GameVoiceCharacterOp Delete(string id) => new(GameVoiceCharacterOpKind.Delete, id);
    public static GameVoiceCharacterOp SetDisplayName(string id, string name) => new(GameVoiceCharacterOpKind.SetDisplayName, id, name);
    public static GameVoiceCharacterOp SetDisabled(string id, bool disabled) => new(GameVoiceCharacterOpKind.SetDisabled, id, Flag: disabled);
    public static GameVoiceCharacterOp SetComment(string id, string comment) => new(GameVoiceCharacterOpKind.SetComment, id, comment);
    public static GameVoiceCharacterOp AddToken(string id, string token) => new(GameVoiceCharacterOpKind.AddToken, id, token);
    public static GameVoiceCharacterOp RemoveToken(string id, string token) => new(GameVoiceCharacterOpKind.RemoveToken, id, token);
    public static GameVoiceCharacterOp AddNpcId(string id, uint npcId) => new(GameVoiceCharacterOpKind.AddNpcId, id, NpcId: npcId);
    public static GameVoiceCharacterOp RemoveNpcId(string id, uint npcId) => new(GameVoiceCharacterOpKind.RemoveNpcId, id, NpcId: npcId);
    public static GameVoiceCharacterOp AddName(string id, string name) => new(GameVoiceCharacterOpKind.AddName, id, name);
    public static GameVoiceCharacterOp RemoveName(string id, string name) => new(GameVoiceCharacterOpKind.RemoveName, id, name);
    public static GameVoiceCharacterOp AddContextName(string id, GameVoiceCharacterContextName contextName) =>
        new(GameVoiceCharacterOpKind.AddContextName, id, ContextName: contextName);
    public static GameVoiceCharacterOp RemoveContextName(string id, GameVoiceCharacterContextName contextName) =>
        new(GameVoiceCharacterOpKind.RemoveContextName, id, ContextName: contextName);
    public static GameVoiceCharacterOp SetSplit(string id, string language, IReadOnlyList<string> patches) =>
        new(GameVoiceCharacterOpKind.SetSplit, id, Language: language, Patches: patches);
    public static GameVoiceCharacterOp ClearSplit(string id, string language) => new(GameVoiceCharacterOpKind.ClearSplit, id, Language: language);
    public static GameVoiceCharacterOp IgnoreToken(string token) => new(GameVoiceCharacterOpKind.IgnoreToken, Text: token);
    public static GameVoiceCharacterOp UnignoreToken(string token) => new(GameVoiceCharacterOpKind.UnignoreToken, Text: token);
    public static GameVoiceCharacterOp AddGenericName(string name) => new(GameVoiceCharacterOpKind.AddGenericName, Text: name);
    public static GameVoiceCharacterOp RemoveGenericName(string name) => new(GameVoiceCharacterOpKind.RemoveGenericName, Text: name);
}

/// <summary>Why an op was refused. The UI maps these to localized texts.</summary>
public enum GameVoiceCharacterOpError
{
    None,
    UnknownCharacter,
    /// <summary>The base character is hidden; reset it to the base first.</summary>
    CharacterDeleted,
    /// <summary>Reset to base on an own character (it has no base).</summary>
    ResetOwnCharacter,
    EmptyValue,
    InvalidNpcId,
    /// <summary>A generic name (<c>???</c>) as a plain name; use a context name instead.</summary>
    GenericName,
    ContextNameWithoutCondition,
    InvalidLanguage,
    InvalidPatch,
    InvalidQuestId,
}

/// <summary>Outcome of an op: <see cref="CreatedId"/> is set for <see cref="GameVoiceCharacterOpKind.Create"/>.</summary>
public sealed record GameVoiceCharacterOpResult(GameVoiceCharacterOpError Error = GameVoiceCharacterOpError.None, string? CreatedId = null)
{
    public bool Success => Error == GameVoiceCharacterOpError.None;

    public static readonly GameVoiceCharacterOpResult Ok = new();
}

/// <summary>
/// Result of folding one op into the edits: the new edits (the input instance when refused or
/// unchanged), whether their content changed (= save needed) and the op result.
/// </summary>
public sealed record GameVoiceCharacterFoldResult(GameVoiceCharacterEditsFile Edits, bool Changed, GameVoiceCharacterOpResult Result);
