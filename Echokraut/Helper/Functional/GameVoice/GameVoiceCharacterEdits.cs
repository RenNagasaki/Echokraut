using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Echokraut.DataClasses;

namespace Echokraut.Helper.Functional.GameVoice;

/// <summary>
/// The only way the local edits file changes: folds one <see cref="GameVoiceCharacterOp"/> into the
/// per-character deltas. Pure and idempotent: folding the same op twice yields equal edits, and a
/// delta's <c>updatedUtc</c> moves only when its content changed. The inputs are never mutated.
/// </summary>
public static class GameVoiceCharacterEdits
{
    /// <summary>Client language codes of context names and splits.</summary>
    public static readonly IReadOnlyList<string> Languages = new[] { "DE", "EN", "FR", "JA" };

    /// <summary>Quest row ids start here (<c>StoryContext.QuestId</c>).</summary>
    public const uint FirstQuestId = 65536;

    /// <param name="current">The merged set before the op (built from <paramref name="edits"/>).</param>
    public static GameVoiceCharacterFoldResult Fold(GameVoiceCharacterEditsFile edits, GameVoiceCharacterSet current,
        GameVoiceCharacterOp op, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(edits);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(op);

        var next = edits.Clone();
        var result = FoldInto(next, current, op, utcNow);
        return Finish(edits, next, result, utcNow);
    }

    /// <summary>
    /// Drops the delta of a base (or <see cref="GameVoiceCharacterOrigin.BaseRemoved"/>) character.
    /// Refused with <see cref="GameVoiceCharacterOpError.ResetOwnCharacter"/> for an own character.
    /// </summary>
    public static GameVoiceCharacterFoldResult ResetToBase(GameVoiceCharacterEditsFile edits, GameVoiceCharacterSet current,
        string characterId, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(edits);
        ArgumentNullException.ThrowIfNull(current);
        var character = current.Find(characterId);
        if (character == null) return Refused(edits, GameVoiceCharacterOpError.UnknownCharacter);
        if (character.Origin is GameVoiceCharacterOrigin.Own or GameVoiceCharacterOrigin.SupersededByBase)
            return Refused(edits, GameVoiceCharacterOpError.ResetOwnCharacter);
        var next = edits.Clone();
        next.Characters.RemoveAll(d => d.Id == characterId);
        return Finish(edits, next, GameVoiceCharacterOpResult.Ok, utcNow);
    }

    private static GameVoiceCharacterOpResult FoldInto(GameVoiceCharacterEditsFile next, GameVoiceCharacterSet current,
        GameVoiceCharacterOp op, DateTime utcNow)
    {
        switch (op.Kind)
        {
            case GameVoiceCharacterOpKind.Create:
                return Create(next, current, op.Text, utcNow);
            case GameVoiceCharacterOpKind.IgnoreToken:
            case GameVoiceCharacterOpKind.UnignoreToken:
            {
                var token = VoiceExtractKey.Normalize(op.Text ?? "");
                if (token.Length == 0) return Error(GameVoiceCharacterOpError.EmptyValue);
                var inBase = current.IgnoredTokens.Any(t => t.Value == token && t.Origin == GameVoiceItemOrigin.Base);
                if (op.Kind == GameVoiceCharacterOpKind.IgnoreToken)
                    AddValue(next.AddIgnoredTokens, next.RemoveIgnoredTokens, token, t => t, current.IsIgnoredToken(token));
                else
                    RemoveValue(next.AddIgnoredTokens, next.RemoveIgnoredTokens, token, t => t, inBase);
                return GameVoiceCharacterOpResult.Ok;
            }
            case GameVoiceCharacterOpKind.AddGenericName:
            case GameVoiceCharacterOpKind.RemoveGenericName:
            {
                var name = (op.Text ?? "").Trim();
                var normalized = VoiceExtractKey.Normalize(name);
                if (normalized.Length == 0) return Error(GameVoiceCharacterOpError.EmptyValue);
                var inBase = current.GenericNames.Any(g => VoiceExtractKey.Normalize(g.Value) == normalized && g.Origin == GameVoiceItemOrigin.Base);
                if (op.Kind == GameVoiceCharacterOpKind.AddGenericName)
                    AddValue(next.AddGenericNames, next.RemoveGenericNames, name, VoiceExtractKey.Normalize, current.IsGenericName(name));
                else
                    RemoveValue(next.AddGenericNames, next.RemoveGenericNames, name, VoiceExtractKey.Normalize, inBase);
                return GameVoiceCharacterOpResult.Ok;
            }
        }

        var character = current.Find(op.CharacterId);
        if (character == null) return Error(GameVoiceCharacterOpError.UnknownCharacter);

        if (op.Kind == GameVoiceCharacterOpKind.Delete)
        {
            if (character.Origin == GameVoiceCharacterOrigin.Base) DeltaOf(next, character).Deleted = true;
            else next.Characters.RemoveAll(d => d.Id == character.Id);
            return GameVoiceCharacterOpResult.Ok;
        }
        if (character.Deleted) return Error(GameVoiceCharacterOpError.CharacterDeleted);

        switch (op.Kind)
        {
            case GameVoiceCharacterOpKind.SetDisplayName:
            {
                var name = (op.Text ?? "").Trim();
                if (name.Length == 0) return Error(GameVoiceCharacterOpError.EmptyValue);
                if (name != character.DisplayName) DeltaOf(next, character).DisplayName = name;
                return GameVoiceCharacterOpResult.Ok;
            }
            case GameVoiceCharacterOpKind.SetDisabled:
                if (op.Flag != character.Disabled) DeltaOf(next, character).Disabled = op.Flag;
                return GameVoiceCharacterOpResult.Ok;
            case GameVoiceCharacterOpKind.SetComment:
            {
                var comment = op.Text ?? "";
                if (comment != character.Comment) DeltaOf(next, character).Comment = comment;
                return GameVoiceCharacterOpResult.Ok;
            }
            case GameVoiceCharacterOpKind.AddToken:
            case GameVoiceCharacterOpKind.RemoveToken:
            {
                var token = VoiceExtractKey.Normalize(op.Text ?? "");
                if (token.Length == 0) return Error(GameVoiceCharacterOpError.EmptyValue);
                if (op.Kind == GameVoiceCharacterOpKind.RemoveToken)
                {
                    RemoveItem(next, character, i => i.Tokens, character.Tokens, token, t => t);
                    return GameVoiceCharacterOpResult.Ok;
                }
                foreach (var other in current.ByToken(token).Select(h => h.Character).Where(c => c.Id != character.Id))
                    RemoveItem(next, other, i => i.Tokens, other.Tokens, token, t => t);
                AddItem(next, character, i => i.Tokens, character.Tokens, token, t => t);
                return GameVoiceCharacterOpResult.Ok;
            }
            case GameVoiceCharacterOpKind.AddNpcId:
            case GameVoiceCharacterOpKind.RemoveNpcId:
            {
                if (op.NpcId == 0) return Error(GameVoiceCharacterOpError.InvalidNpcId);
                if (op.Kind == GameVoiceCharacterOpKind.AddNpcId) AddItem(next, character, i => i.NpcIds, character.NpcIds, op.NpcId, IdKey);
                else RemoveItem(next, character, i => i.NpcIds, character.NpcIds, op.NpcId, IdKey);
                return GameVoiceCharacterOpResult.Ok;
            }
            case GameVoiceCharacterOpKind.AddName:
            case GameVoiceCharacterOpKind.RemoveName:
            {
                var name = (op.Text ?? "").Trim();
                if (VoiceExtractKey.Normalize(name).Length == 0) return Error(GameVoiceCharacterOpError.EmptyValue);
                if (op.Kind == GameVoiceCharacterOpKind.RemoveName)
                {
                    RemoveItem(next, character, i => i.Names, character.Names, name, VoiceExtractKey.Normalize);
                    return GameVoiceCharacterOpResult.Ok;
                }
                if (current.IsGenericName(name)) return Error(GameVoiceCharacterOpError.GenericName);
                AddItem(next, character, i => i.Names, character.Names, name, VoiceExtractKey.Normalize);
                return GameVoiceCharacterOpResult.Ok;
            }
            case GameVoiceCharacterOpKind.AddContextName:
            {
                var (contextName, error) = ValidContextName(op.ContextName);
                if (error != GameVoiceCharacterOpError.None) return Error(error);
                AddItem(next, character, i => i.ContextNames, character.ContextNames, contextName!, ContextKey);
                return GameVoiceCharacterOpResult.Ok;
            }
            case GameVoiceCharacterOpKind.RemoveContextName:
                if (op.ContextName == null) return Error(GameVoiceCharacterOpError.EmptyValue);
                RemoveItem(next, character, i => i.ContextNames, character.ContextNames, op.ContextName.Clone(), ContextKey);
                return GameVoiceCharacterOpResult.Ok;
            case GameVoiceCharacterOpKind.SetSplit:
            {
                var language = LanguageOf(op.Language);
                if (language == null) return Error(GameVoiceCharacterOpError.InvalidLanguage);
                var patches = (op.Patches ?? Array.Empty<string>()).ToList();
                if (!ValidBoundaries(patches)) return Error(GameVoiceCharacterOpError.InvalidPatch);
                var delta = DeltaOf(next, character);
                var existing = delta.Splits.FirstOrDefault(s => string.Equals(s.Language, language, StringComparison.OrdinalIgnoreCase));
                if (existing == null) delta.Splits.Add(new GameVoiceCharacterSplit { Language = language, BoundaryPatches = patches });
                else if (!existing.BoundaryPatches.SequenceEqual(patches, StringComparer.Ordinal)) existing.BoundaryPatches = patches;
                return GameVoiceCharacterOpResult.Ok;
            }
            case GameVoiceCharacterOpKind.ClearSplit:
            {
                var language = LanguageOf(op.Language);
                if (language == null) return Error(GameVoiceCharacterOpError.InvalidLanguage);
                next.Characters.FirstOrDefault(d => d.Id == character.Id)?.Splits
                    .RemoveAll(s => string.Equals(s.Language, language, StringComparison.OrdinalIgnoreCase));
                return GameVoiceCharacterOpResult.Ok;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(op), op.Kind, "Unknown op kind.");
        }
    }

    private static GameVoiceCharacterOpResult Create(GameVoiceCharacterEditsFile next, GameVoiceCharacterSet current, string? displayName,
        DateTime utcNow)
    {
        var name = (displayName ?? "").Trim();
        if (name.Length == 0) return Error(GameVoiceCharacterOpError.EmptyValue);
        var taken = current.Characters.Select(c => c.Id).Concat(next.Characters.Select(d => d.Id)).ToList();
        var id = GameVoiceCharacterId.NewUserId(name, taken);
        next.Characters.Add(new GameVoiceCharacterDelta { Id = id, Created = true, DisplayName = name, UpdatedUtc = utcNow });
        return new GameVoiceCharacterOpResult(CreatedId: id);
    }

    /// <summary>Checks a context name and returns a cleaned copy (trimmed, language upper case, quests sorted).</summary>
    private static (GameVoiceCharacterContextName? ContextName, GameVoiceCharacterOpError Error) ValidContextName(GameVoiceCharacterContextName? input)
    {
        if (input == null) return (null, GameVoiceCharacterOpError.EmptyValue);
        var c = input.Clone();
        c.Name = c.Name.Trim();
        if (VoiceExtractKey.Normalize(c.Name).Length == 0) return (null, GameVoiceCharacterOpError.EmptyValue);
        if (c.Language.Length > 0)
        {
            var language = LanguageOf(c.Language);
            if (language == null) return (null, GameVoiceCharacterOpError.InvalidLanguage);
            c.Language = language;
        }
        c.QuestIds = c.QuestIds.Distinct().OrderBy(q => q).ToList();
        if (c.QuestIds.Any(q => q < FirstQuestId)) return (null, GameVoiceCharacterOpError.InvalidQuestId);
        c.FromPatch = c.FromPatch.Trim();
        c.ToPatch = c.ToPatch.Trim();
        if ((c.FromPatch.Length > 0 && !IsPatchToken(c.FromPatch)) || (c.ToPatch.Length > 0 && !IsPatchToken(c.ToPatch)))
            return (null, GameVoiceCharacterOpError.InvalidPatch);
        if (!c.HasCondition) return (null, GameVoiceCharacterOpError.ContextNameWithoutCondition);
        return (c, GameVoiceCharacterOpError.None);
    }

    /// <summary>Five ASCII digits, the clip boundary token form (<c>06100</c>).</summary>
    public static bool IsPatchToken(string? token) => token is { Length: 5 } && token.All(ch => ch is >= '0' and <= '9');

    private static bool ValidBoundaries(IReadOnlyList<string> patches)
    {
        for (var i = 0; i < patches.Count; i++)
        {
            if (!IsPatchToken(patches[i])) return false;
            if (i > 0 && string.CompareOrdinal(patches[i - 1], patches[i]) >= 0) return false;
        }
        return true;
    }

    private static string? LanguageOf(string? language)
    {
        var upper = (language ?? "").Trim().ToUpperInvariant();
        return Languages.Contains(upper) ? upper : null;
    }

    private static string IdKey(uint id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string ContextKey(GameVoiceCharacterContextName c) => c.MatchKey();

    private static GameVoiceCharacterDelta DeltaOf(GameVoiceCharacterEditsFile next, GameVoiceCharacter character)
    {
        var delta = next.Characters.FirstOrDefault(d => d.Id == character.Id);
        if (delta != null) return delta;
        delta = new GameVoiceCharacterDelta { Id = character.Id };
        next.Characters.Add(delta);
        return delta;
    }

    /// <summary>An add cancels a pending remove (restoring the base item); otherwise records it unless already present.</summary>
    private static void AddItem<T>(GameVoiceCharacterEditsFile next, GameVoiceCharacter character,
        Func<GameVoiceCharacterItems, List<T>> list, IReadOnlyList<GameVoiceCharacterItem<T>> merged, T value, Func<T, string> key)
    {
        var present = merged.Any(i => key(i.Value) == key(value));
        var delta = next.Characters.FirstOrDefault(d => d.Id == character.Id);
        var pendingRemove = delta != null && list(delta.Remove).Any(v => key(v) == key(value));
        if (present && !pendingRemove) return;
        delta = DeltaOf(next, character);
        AddValue(list(delta.Add), list(delta.Remove), value, key, present);
    }

    /// <summary>A remove cancels a pending add; a base item is recorded in <c>remove</c>.</summary>
    private static void RemoveItem<T>(GameVoiceCharacterEditsFile next, GameVoiceCharacter character,
        Func<GameVoiceCharacterItems, List<T>> list, IReadOnlyList<GameVoiceCharacterItem<T>> merged, T value, Func<T, string> key)
    {
        var inBase = merged.Any(i => key(i.Value) == key(value) && i.Origin == GameVoiceItemOrigin.Base);
        var delta = next.Characters.FirstOrDefault(d => d.Id == character.Id);
        if (delta == null && !inBase) return;
        delta = DeltaOf(next, character);
        RemoveValue(list(delta.Add), list(delta.Remove), value, key, inBase);
    }

    private static void AddValue<T>(List<T> add, List<T> remove, T value, Func<T, string> key, bool present)
    {
        if (remove.RemoveAll(v => key(v) == key(value)) > 0) return;
        if (!present && !add.Any(v => key(v) == key(value))) add.Add(value);
    }

    private static void RemoveValue<T>(List<T> add, List<T> remove, T value, Func<T, string> key, bool inBase)
    {
        add.RemoveAll(v => key(v) == key(value));
        if (inBase && !remove.Any(v => key(v) == key(value))) remove.Add(value);
    }

    private static GameVoiceCharacterFoldResult Finish(GameVoiceCharacterEditsFile before, GameVoiceCharacterEditsFile next,
        GameVoiceCharacterOpResult result, DateTime utcNow)
    {
        if (!result.Success) return new GameVoiceCharacterFoldResult(before, false, result);
        next.Characters.RemoveAll(d => d.IsEmpty);

        var oldContent = before.Clone().Characters.GroupBy(d => d.Id)
            .ToDictionary(g => g.Key, g => ContentOf(g.First()), StringComparer.Ordinal);
        foreach (var delta in next.Characters)
            if (!oldContent.TryGetValue(delta.Id, out var old) || old != ContentOf(delta))
                delta.UpdatedUtc = utcNow;
        return ContentOf(before) != ContentOf(next)
            ? new GameVoiceCharacterFoldResult(next, true, result)
            : new GameVoiceCharacterFoldResult(before, false, result);
    }

    private static string ContentOf(GameVoiceCharacterDelta delta)
    {
        var copy = delta.Clone();
        copy.UpdatedUtc = default;
        return JsonSerializer.Serialize(copy);
    }

    private static string ContentOf(GameVoiceCharacterEditsFile edits)
    {
        var copy = edits.Clone();
        foreach (var d in copy.Characters) d.UpdatedUtc = default;
        return JsonSerializer.Serialize(copy);
    }

    private static GameVoiceCharacterOpResult Error(GameVoiceCharacterOpError error) => new(error);

    private static GameVoiceCharacterFoldResult Refused(GameVoiceCharacterEditsFile edits, GameVoiceCharacterOpError error) =>
        new(edits, false, new GameVoiceCharacterOpResult(error));
}
