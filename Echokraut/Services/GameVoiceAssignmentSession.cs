using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;

namespace Echokraut.Services;

/// <summary>
/// Walks the batch's matching report (<c>game_voice_unmatched_&lt;lang&gt;.json</c>, plan §11.5) one
/// token at a time for the "Assign game voices" section of the Game Data Tools: assign to a
/// game-voice character, mark as "no game voice", skip. Every decision is one op on the
/// game-voice characters (local edits, effective immediately, no re-ranking: the index is per
/// token); the repo export collects them. UI-free so it is testable; the window only shows
/// <see cref="Current"/> and calls the actions.
/// </summary>
public sealed class GameVoiceAssignmentSession
{
    private static readonly JsonSerializerOptions ReadOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly IGameVoiceCharacterService _characters;
    private readonly List<GameVoiceUnmatchedToken> _entries;
    private readonly Func<DateTime> _utcNow;

    /// <summary>
    /// Assigns to game-voice characters: <see cref="Assign"/> adds the token to the character with
    /// that name (or, failing that, that unique display name) or creates an own character;
    /// <see cref="Disable"/> ignores the token.
    /// </summary>
    public GameVoiceAssignmentSession(IGameVoiceCharacterService characters, GameVoiceUnmatchedReport report, Func<DateTime>? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(characters);
        ArgumentNullException.ThrowIfNull(report);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        var set = characters.Current;
        // Tokens a character lists or the ignored list holds since the report was written are done.
        var covered = new HashSet<string>(set.IgnoredTokens.Select(t => t.Value), StringComparer.Ordinal);
        foreach (var c in set.Characters.Where(c => c.IsActive))
            covered.UnionWith(c.Tokens.Select(t => t.Value));
        _characters = characters;
        _entries = Open(report, covered);
    }

    private bool AssignToCharacter(GameVoiceUnmatchedToken entry, string name)
    {
        var set = _characters.Current;
        if (set.IsGenericName(name)) return false;
        // A name already in several characters is a conflict; one more character would not fix it.
        var byName = set.ByName(name);
        if (byName.Count > 1 || byName.Any(h => h.Conflicted)) return false;
        var target = TargetOf(set, name);
        if (target == null)
        {
            var created = _characters.Apply(GameVoiceCharacterOp.Create(name));
            if (!created.Success || created.CreatedId == null) return false;
            target = created.CreatedId;
            if (!_characters.Apply(GameVoiceCharacterOp.AddName(target, name)).Success) return false;
            _characters.Apply(GameVoiceCharacterOp.SetComment(target, $"assigned {_utcNow():yyyy-MM-dd}, {entry.Clips} clip(s)"));
        }
        return _characters.Apply(GameVoiceCharacterOp.AddToken(target, entry.Token)).Success;
    }

    /// <summary>The character whose (usable) name is <paramref name="name"/>, else the only one with that display name.</summary>
    private static string? TargetOf(GameVoiceCharacterSet set, string name)
    {
        var byName = set.ByName(name);
        if (byName.Count == 1) return byName[0].Character.Id;
        var normalized = VoiceExtractKey.Normalize(name);
        var byDisplay = set.Characters.Where(c => c.IsActive && VoiceExtractKey.Normalize(c.DisplayName) == normalized).ToList();
        return byDisplay.Count == 1 ? byDisplay[0].Id : null;
    }

    private static List<GameVoiceUnmatchedToken> Open(GameVoiceUnmatchedReport report, HashSet<string> covered) =>
        report.Unmatched.Concat(report.Ambiguous)
            .Where(e => !covered.Contains(VoiceExtractKey.Normalize(e.Token)))
            .ToList();

    /// <summary>Reads a report file; null when missing or unreadable.</summary>
    public static GameVoiceUnmatchedReport? Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<GameVoiceUnmatchedReport>(File.ReadAllText(path), ReadOpts) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public int Count => _entries.Count;

    /// <summary>0-based position; == <see cref="Count"/> when every entry was handled.</summary>
    public int Index { get; private set; }

    public GameVoiceUnmatchedToken? Current => Index < _entries.Count ? _entries[Index] : null;

    public int Assigned { get; private set; }
    public int Disabled { get; private set; }

    /// <summary>The best suggestion of the current entry, or empty — what the name field starts with.</summary>
    public string SuggestedName => Current?.Suggestions.FirstOrDefault()?.NpcName ?? "";

    /// <summary>
    /// Assigns the current token to <paramref name="name"/>: the character with that name, else the
    /// only one with that display name, else a new own character with that name; a generic name
    /// (<c>???</c>) is refused.
    /// </summary>
    public bool Assign(string name)
    {
        var entry = Current;
        var trimmed = (name ?? "").Trim();
        if (entry == null || trimmed.Length == 0) return false;
        if (!AssignToCharacter(entry, trimmed)) return false;
        Assigned++;
        Index++;
        return true;
    }

    /// <summary>"No game voice" for the current token (ignored token).</summary>
    public bool Disable()
    {
        var entry = Current;
        if (entry == null || !_characters.Apply(GameVoiceCharacterOp.IgnoreToken(entry.Token)).Success) return false;
        Disabled++;
        Index++;
        return true;
    }

    public void Skip()
    {
        if (Index < _entries.Count) Index++;
    }

    public void Back()
    {
        if (Index > 0) Index--;
    }
}
