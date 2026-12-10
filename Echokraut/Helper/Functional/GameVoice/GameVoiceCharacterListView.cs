using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Echokraut.DataClasses;
using Echokraut.Localization;

namespace Echokraut.Helper.Functional.GameVoice;

/// <summary>Whether a plain name of a game-voice character owns speaker tokens (Design: names).</summary>
public enum GameVoiceNameOwnership
{
    /// <summary>Not looked up yet.</summary>
    Unknown,
    /// <summary>The name resolves to npc ids with exactly one English name: it owns that name's tokens.</summary>
    OwnsTokens,
    /// <summary>No npc id carries the name: it matches live speakers only.</summary>
    NoIds,
    /// <summary>The ids carry several English names: it matches live speakers only.</summary>
    Ambiguous,
}

/// <summary>What the NPC edit window's game-voice button does.</summary>
public enum GameVoiceNpcEditAction
{
    /// <summary>Opens <see cref="GameVoiceNpcEditPlan.CharacterId"/>.</summary>
    Open,
    /// <summary>Creates an own character with the plan's ops and opens it.</summary>
    Create,
    /// <summary>Several characters match: opens the list window searching for the name.</summary>
    ShowConflict,
    /// <summary>A generic name without a quest line: nothing to create yet.</summary>
    NeedsLine,
    /// <summary>Take over of an automatic speaker with a generic name: nothing to create.</summary>
    Refused,
}

/// <summary>What a row of the characters window stands for: a character (opens it) or an automatic speaker (taken over).</summary>
public abstract record GameVoiceCharacterRowTag
{
    public sealed record Character(string Id) : GameVoiceCharacterRowTag;
    public sealed record Automatic(GameVoiceAutomaticSpeaker Speaker) : GameVoiceCharacterRowTag;
}

/// <summary>One row of the characters window: name, detail column, button text and what it stands for.</summary>
public sealed record GameVoiceCharacterRow(string Text, string Detail, string Button, GameVoiceCharacterRowTag Tag);

/// <summary>
/// Decision of the NPC edit window's game-voice button. For <see cref="GameVoiceNpcEditAction.Create"/> the ops after
/// <c>Create(DisplayName)</c> come from <see cref="OpsFor"/> with the created id.
/// </summary>
public sealed record GameVoiceNpcEditPlan(
    GameVoiceNpcEditAction Action,
    string? CharacterId,
    string DisplayName,
    string? PlainName,
    IReadOnlyList<uint> NpcIds,
    GameVoiceCharacterContextName? ContextName)
{
    public IReadOnlyList<GameVoiceCharacterOp> OpsFor(string createdId)
    {
        var ops = new List<GameVoiceCharacterOp>();
        if (PlainName != null) ops.Add(GameVoiceCharacterOp.AddName(createdId, PlainName));
        ops.AddRange(NpcIds.Select(id => GameVoiceCharacterOp.AddNpcId(createdId, id)));
        if (ContextName != null) ops.Add(GameVoiceCharacterOp.AddContextName(createdId, ContextName));
        return ops;
    }
}

/// <summary>
/// Pure logic of the game-voice character windows (list, detail, NPC edit line): filter, sort, origin, conflict and
/// ownership labels, parsing of the input fields and the NPC edit button decision. Texts go through <see cref="Loc"/>.
/// </summary>
public static class GameVoiceCharacterListView
{
    public const string OptInHint = "Turn on the game-voice reference first (Voices tab).";
    public const string NeedsLineButton = "Speak a line of this NPC first";

    /// <summary>
    /// Characters whose display name, id, one of the names or one of the tokens contains <paramref name="query"/>
    /// (trimmed, case-insensitive), sorted by display name, then id. Hidden and superseded ones are included.
    /// </summary>
    public static List<GameVoiceCharacter> Filter(IEnumerable<GameVoiceCharacter> characters, string? query)
    {
        var q = (query ?? "").Trim();
        return characters
            .Where(c => q.Length == 0 || Matches(c, q))
            .OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Id, StringComparer.Ordinal)
            .ToList();
    }

    private static bool Matches(GameVoiceCharacter c, string q) =>
        Contains(c.DisplayName, q) || Contains(c.Id, q)
        || c.Names.Any(n => Contains(n.Value, q))
        || c.Tokens.Any(t => Contains(t.Value, q));

    private static bool Contains(string? value, string q) => (value ?? "").Contains(q, StringComparison.OrdinalIgnoreCase);

    /// <summary>Origin of a character as shown in the lists: hidden wins, then the origin, a changed base character is marked.</summary>
    public static string OriginText(GameVoiceCharacter c)
    {
        if (c.Deleted) return Loc.S("Hidden");
        var origin = c.Origin switch
        {
            GameVoiceCharacterOrigin.Own => Loc.S("Own"),
            GameVoiceCharacterOrigin.BaseRemoved => Loc.S("Removed from the base"),
            GameVoiceCharacterOrigin.SupersededByBase => Loc.S("Contained in the base (own copy)"),
            _ => c.HasDelta ? Loc.S("Base, changed") : Loc.S("Base"),
        };
        return c.Disabled ? origin + ", " + Loc.S("disabled") : origin;
    }

    public static string ItemOriginText(GameVoiceItemOrigin origin) => origin == GameVoiceItemOrigin.Own ? Loc.S("Own") : Loc.S("Base");

    /// <summary>Findings that name the character.</summary>
    public static List<GameVoiceCharacterConflict> ConflictsOf(GameVoiceCharacterSet set, string characterId) =>
        set.Conflicts.Where(c => c.Items.Any(i => i.CharacterId == characterId)).ToList();

    /// <summary>Second column of a character row: explicit token count, origin, conflict or warning marker.</summary>
    public static string RowDetail(GameVoiceCharacter c, GameVoiceCharacterSet set)
    {
        var parts = new List<string>
        {
            string.Format(CultureInfo.InvariantCulture, Loc.S("{0} token(s)"), c.Tokens.Count),
            OriginText(c),
        };
        var conflicts = ConflictsOf(set, c.Id);
        if (conflicts.Any(x => !x.IsWarning)) parts.Add(Loc.S("conflict"));
        else if (conflicts.Count > 0) parts.Add(Loc.S("warning"));
        return string.Join(" · ", parts);
    }

    /// <summary>One finding as a sentence, the characters by display name.</summary>
    public static string ConflictText(GameVoiceCharacterConflict conflict, GameVoiceCharacterSet set)
    {
        var names = string.Join(", ", conflict.CharacterIds.Select(id => set.Find(id)?.DisplayName ?? id));
        var format = conflict.Kind switch
        {
            GameVoiceCharacterConflictKind.TokenInTwo => "Token {0} is in several game voice characters: {1}",
            GameVoiceCharacterConflictKind.NpcIdInTwo => "NPC id {0} is in several game voice characters: {1}",
            GameVoiceCharacterConflictKind.NameInTwo => "Name {0} is in several game voice characters: {1}",
            GameVoiceCharacterConflictKind.GenericName => "{0} is a generic name, use it as a context name ({1})",
            GameVoiceCharacterConflictKind.ContextNameWithoutCondition => "Context name {0} needs a quest or a patch range ({1})",
            GameVoiceCharacterConflictKind.ContextNameOverlap => "Context name {0} overlaps in: {1}",
            _ => "Empty game voice character (no NPC id, name, token or context name): {1}",
        };
        return string.Format(CultureInfo.InvariantCulture, Loc.S(format), conflict.Value, names);
    }

    /// <summary>
    /// Whether a plain name owns tokens: <paramref name="ids"/> = ids carrying the name in any client language,
    /// <paramref name="rows"/> = npc rows with their English names (rows of other ids are ignored).
    /// </summary>
    public static GameVoiceNameOwnership NameOwnership(IReadOnlyCollection<uint> ids, IEnumerable<GameVoiceNpcInfo> rows)
    {
        if (ids.Count == 0) return GameVoiceNameOwnership.NoIds;
        var englishNames = rows
            .Where(r => ids.Contains(r.NpcId) && !string.IsNullOrWhiteSpace(r.EnglishName))
            .Select(r => VoiceExtractKey.Normalize(r.EnglishName))
            .Distinct(StringComparer.Ordinal)
            .Count();
        return englishNames switch
        {
            0 => GameVoiceNameOwnership.NoIds,
            1 => GameVoiceNameOwnership.OwnsTokens,
            _ => GameVoiceNameOwnership.Ambiguous,
        };
    }

    /// <summary>Mark next to a name: generic, conflict, or why it owns no tokens; empty when nothing is wrong.</summary>
    public static string NameMark(bool generic, bool conflicted, GameVoiceNameOwnership ownership)
    {
        if (generic) return Loc.S("generic name, use a context name");
        if (conflicted) return Loc.S("conflict");
        return ownership switch
        {
            GameVoiceNameOwnership.NoIds => Loc.S("matches speakers only, owns no tokens"),
            GameVoiceNameOwnership.Ambiguous => Loc.S("ambiguous, matches speakers only, owns no tokens"),
            _ => string.Empty,
        };
    }

    /// <summary>Localized reason for a refused op; empty for success.</summary>
    public static string OpErrorText(GameVoiceCharacterOpError error) => error switch
    {
        GameVoiceCharacterOpError.None => string.Empty,
        GameVoiceCharacterOpError.UnknownCharacter => Loc.S("This game voice character no longer exists."),
        GameVoiceCharacterOpError.CharacterDeleted => Loc.S("This game voice character is hidden; reset it to the base first."),
        GameVoiceCharacterOpError.ResetOwnCharacter => Loc.S("An own game voice character has no base to reset to."),
        GameVoiceCharacterOpError.EmptyValue => Loc.S("Enter a value first."),
        GameVoiceCharacterOpError.InvalidNpcId => Loc.S("Not a valid NPC id."),
        GameVoiceCharacterOpError.GenericName => Loc.S("This is a generic name (e.g. ???): add it as a context name with a quest or a patch range instead."),
        GameVoiceCharacterOpError.ContextNameWithoutCondition => Loc.S("A context name needs a quest id or a patch range."),
        GameVoiceCharacterOpError.InvalidLanguage => Loc.S("Unknown language (DE, EN, FR, JA or empty)."),
        GameVoiceCharacterOpError.InvalidPatch => Loc.S("A patch is a 5-digit token such as 06100."),
        GameVoiceCharacterOpError.InvalidQuestId => Loc.S("A quest id starts at 65536."),
        _ => error.ToString(),
    };

    /// <summary>The NPC edit window's line: "Game voice: ..." for a resolution (null = still looking).</summary>
    public static string ResolutionText(GameVoiceSpeakerResolution? resolution, GameVoiceCharacterSet set)
    {
        if (resolution == null) return Loc.S("Game voice: checking...");
        var name = resolution.CharacterId is { } id ? set.Find(id)?.DisplayName ?? id : "";
        var tokens = resolution.Tokens.Count == 0 ? Loc.S("no tokens") : string.Join(", ", resolution.Tokens);
        var text = resolution.Source switch
        {
            GameVoiceResolutionSource.NpcId => string.Format(CultureInfo.InvariantCulture, Loc.S("{0} (by NPC id): {1}"), name, tokens),
            GameVoiceResolutionSource.Name => string.Format(CultureInfo.InvariantCulture, Loc.S("{0} (by name): {1}"), name, tokens),
            GameVoiceResolutionSource.ContextName => string.Format(CultureInfo.InvariantCulture, Loc.S("{0} (by context name): {1}"), name, tokens),
            GameVoiceResolutionSource.Automatic => string.Format(CultureInfo.InvariantCulture, Loc.S("automatic: {0}"), tokens),
            GameVoiceResolutionSource.Disabled => string.Format(CultureInfo.InvariantCulture, Loc.S("none ({0} is disabled)"), name),
            GameVoiceResolutionSource.Conflict => Loc.S("conflict, no game voice"),
            GameVoiceResolutionSource.Unavailable => Loc.S("off (the game-voice reference is turned off)"),
            _ => Loc.S("none"),
        };
        return string.Format(CultureInfo.InvariantCulture, Loc.S("Game voice: {0}"), text);
    }

    /// <summary>Label of the NPC edit window's game-voice button for a plan (null = still looking).</summary>
    public static string NpcEditButtonText(GameVoiceNpcEditPlan? plan) => plan?.Action switch
    {
        GameVoiceNpcEditAction.Open => Loc.S("Open game voice character"),
        GameVoiceNpcEditAction.Create => Loc.S("Create game voice character"),
        GameVoiceNpcEditAction.ShowConflict => Loc.S("Show conflicting game voice characters"),
        GameVoiceNpcEditAction.NeedsLine => Loc.S(NeedsLineButton),
        _ => Loc.S("Game voice: checking..."),
    };

    /// <summary>Current owner of a token in the pick list.</summary>
    public static string TokenOwnerText(GameVoiceTokenInfo info, GameVoiceCharacterSet set)
    {
        if (info.Ignored) return Loc.S("No game voice");
        if (info.Conflict != null) return Loc.S("conflict");
        if (info.ExplicitOwnerId is { } explicitId) return set.Find(explicitId)?.DisplayName ?? explicitId;
        if (info.DerivedOwnerId is { } derivedId)
            return string.Format(CultureInfo.InvariantCulture, Loc.S("{0} (derived)"), set.Find(derivedId)?.DisplayName ?? derivedId);
        if (info.AutoOwnerEnglishName is { } english) return string.Format(CultureInfo.InvariantCulture, Loc.S("automatic: {0}"), english);
        return Loc.S("unassigned");
    }

    /// <summary>Second column of a token pick row: clip count, owner, first sample text.</summary>
    public static string TokenDetail(GameVoiceTokenInfo info, GameVoiceCharacterSet set)
    {
        var parts = new List<string>
        {
            string.Format(CultureInfo.InvariantCulture, Loc.S("{0} clip(s)"), info.ClipCount),
            TokenOwnerText(info, set),
        };
        if (info.SampleTexts.Count > 0) parts.Add(OneLineText.Of(info.SampleTexts[0]));
        return string.Join(" · ", parts);
    }

    /// <summary>No explicit, derived or automatic owner, not ignored, no conflict: what the pick list shows by default.</summary>
    public static bool IsUnassigned(GameVoiceTokenInfo info) =>
        info is { ExplicitOwnerId: null, DerivedOwnerId: null, AutoOwnerEnglishName: null, Ignored: false, Conflict: null };

    /// <summary>
    /// Tokens whose token, sample texts or owner contain <paramref name="query"/>, only unassigned ones unless
    /// <paramref name="showAll"/>; sorted by clip count, then token.
    /// </summary>
    public static List<GameVoiceTokenInfo> FilterTokens(IEnumerable<GameVoiceTokenInfo> tokens, string? query, GameVoiceCharacterSet set,
        bool showAll)
    {
        var q = (query ?? "").Trim();
        return tokens
            .Where(t => showAll || IsUnassigned(t))
            .Where(t => q.Length == 0 || Contains(t.Token, q) || t.SampleTexts.Any(s => Contains(s, q)) || Contains(TokenOwnerText(t, set), q))
            .OrderByDescending(t => t.ClipCount)
            .ThenBy(t => t.Token, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Search hits the default filter hides (assigned tokens).</summary>
    public static int HiddenAssignedMatches(IReadOnlyCollection<GameVoiceTokenInfo> tokens, string? query, GameVoiceCharacterSet set) =>
        FilterTokens(tokens, query, set, showAll: true).Count - FilterTokens(tokens, query, set, showAll: false).Count;

    public const string HiddenMatchesFormat = "{0} assigned token(s) match - tick \"Show all tokens\"";

    /// <summary>Placeholder of an empty token pick list: how many assigned tokens the filter hides, else "no match".</summary>
    public static string TokenPlaceholder(int hiddenAssigned) => hiddenAssigned > 0
        ? string.Format(CultureInfo.InvariantCulture, Loc.S(HiddenMatchesFormat), hiddenAssigned)
        : Loc.S("No matching tokens.");

    /// <summary>
    /// The characters window's rows: every character plus every automatic speaker, sorted by display name; the query
    /// matches like <see cref="Filter"/> and, for a speaker, its English name, client name or tokens.
    /// </summary>
    public static List<GameVoiceCharacterRow> CharacterRows(IEnumerable<GameVoiceCharacter> characters,
        IEnumerable<GameVoiceAutomaticSpeaker> automatic, string? query, GameVoiceCharacterSet set)
    {
        var q = (query ?? "").Trim();
        var rows = Filter(characters, q)
            .Select(c => (Order: c.Id, Row: new GameVoiceCharacterRow(c.DisplayName, RowDetail(c, set), Loc.S("Open"),
                new GameVoiceCharacterRowTag.Character(c.Id))))
            .Concat(automatic
                .Where(a => q.Length == 0 || Contains(a.EnglishName, q) || Contains(a.Name, q) || a.Tokens.Any(t => Contains(t, q)))
                .Select(a => (Order: a.Owner, Row: new GameVoiceCharacterRow(a.Name, AutomaticDetail(a), Loc.S("Take over"),
                    new GameVoiceCharacterRowTag.Automatic(a)))));
        return rows
            .OrderBy(r => r.Row.Text, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Order, StringComparer.Ordinal)
            .Select(r => r.Row)
            .ToList();
    }

    private static string AutomaticDetail(GameVoiceAutomaticSpeaker a) => string.Join(" · ",
        string.Format(CultureInfo.InvariantCulture, Loc.S("{0} token(s)"), a.Tokens.Count),
        string.Format(CultureInfo.InvariantCulture, Loc.S("{0} clip(s)"), a.ClipCount),
        Loc.S("automatic"));

    /// <summary>The first row standing for a character (the side-effect-free "open first" of the E2E sweep).</summary>
    public static GameVoiceCharacterRow? FirstCharacterRow(IEnumerable<GameVoiceCharacterRow> rows) =>
        rows.FirstOrDefault(r => r.Tag is GameVoiceCharacterRowTag.Character);

    /// <summary>
    /// "Take over" of an automatic speaker: a character carrying its English or client name opens (several: the
    /// conflict); a generic name is refused; else an own character with the client name as display name, the English
    /// name (its tokens are derived through it) and <paramref name="ids"/> (rows carrying only that English name).
    /// </summary>
    public static GameVoiceNpcEditPlan TakeOverPlan(GameVoiceAutomaticSpeaker speaker, GameVoiceCharacterSet set, IReadOnlyList<uint> ids)
    {
        if (set.IsGenericName(speaker.EnglishName) || set.IsGenericName(speaker.Name))
            return new(GameVoiceNpcEditAction.Refused, null, speaker.Name, null, Array.Empty<uint>(), null);
        var hits = set.ByName(speaker.EnglishName).Concat(set.ByName(speaker.Name)).ToList();
        var owners = hits.Select(h => h.Character.Id).Distinct(StringComparer.Ordinal).ToList();
        if (owners.Count == 1 && hits.All(h => !h.Conflicted))
            return new(GameVoiceNpcEditAction.Open, owners[0], speaker.Name, null, Array.Empty<uint>(), null);
        if (owners.Count > 0)
            return new(GameVoiceNpcEditAction.ShowConflict, null, speaker.EnglishName, null, Array.Empty<uint>(), null);
        return new(GameVoiceNpcEditAction.Create, null, speaker.Name, speaker.EnglishName, ids, null);
    }

    /// <summary>One line for a context name: name, language, quests, patch range.</summary>
    public static string ContextNameText(GameVoiceCharacterContextName c)
    {
        var parts = new List<string> { c.Name, c.Language.Length == 0 ? Loc.S("any language") : c.Language };
        if (c.QuestIds.Count > 0)
            parts.Add(string.Format(CultureInfo.InvariantCulture, Loc.S("quests {0}"),
                string.Join(", ", c.QuestIds.Select(q => q.ToString(CultureInfo.InvariantCulture)))));
        if (c.FromPatch.Length > 0) parts.Add(string.Format(CultureInfo.InvariantCulture, Loc.S("from {0}"), c.FromPatch));
        if (c.ToPatch.Length > 0) parts.Add(string.Format(CultureInfo.InvariantCulture, Loc.S("until before {0}"), c.ToPatch));
        return string.Join(" · ", parts);
    }

    /// <summary>The split of one language as text: the patches, or "no split".</summary>
    public static string SplitText(GameVoiceCharacter c, string language)
    {
        var split = c.Splits.FirstOrDefault(s => string.Equals(s.Value.Language, language, StringComparison.OrdinalIgnoreCase));
        return split == null
            ? string.Format(CultureInfo.InvariantCulture, "{0}: {1}", language, Loc.S("no split"))
            : string.Format(CultureInfo.InvariantCulture, "{0}: {1} ({2})", language, string.Join(", ", split.Value.BoundaryPatches),
                ItemOriginText(split.Origin));
    }

    /// <summary>Numbers separated by comma, semicolon or blanks; null when any part is not a number.</summary>
    public static List<uint>? ParseIds(string? text)
    {
        var result = new List<uint>();
        foreach (var part in Split(text))
        {
            if (!uint.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return null;
            if (!result.Contains(id)) result.Add(id);
        }
        return result;
    }

    /// <summary>Patch tokens separated by comma, semicolon or blanks, as written; validation is the op's job.</summary>
    public static List<string> ParsePatches(string? text) => Split(text).Distinct(StringComparer.Ordinal).ToList();

    private static IEnumerable<string> Split(string? text) =>
        (text ?? "").Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>True when the story context names a quest a context name may bind to.</summary>
    public static bool IsQuestContext(StoryContext? context) =>
        context is { QuestId: >= GameVoiceCharacterEdits.FirstQuestId, Source: StoryContextSource.LineQuest or StoryContextSource.LineQuestNotAccepted };

    /// <summary>
    /// Ids of a DB character's instances that may become npc ids: only when every instance id is a known row and all of
    /// them carry one and the same English name (Design: step 1); else none.
    /// </summary>
    public static List<uint> UniqueEnglishNameIds(IReadOnlyCollection<uint> instanceIds, IEnumerable<GameVoiceNpcInfo> rows)
    {
        var ids = instanceIds.Where(i => i != 0).Distinct().ToList();
        if (ids.Count == 0) return new List<uint>();
        var known = rows.Where(r => ids.Contains(r.NpcId)).GroupBy(r => r.NpcId).ToDictionary(g => g.Key, g => g.First().EnglishName);
        if (known.Count != ids.Count) return new List<uint>();
        var english = known.Values.Select(n => VoiceExtractKey.Normalize(n ?? "")).Distinct(StringComparer.Ordinal).ToList();
        return english.Count == 1 && english[0].Length > 0 ? ids.OrderBy(i => i).ToList() : new List<uint>();
    }

    /// <summary>
    /// The NPC edit button: open the resolved character (or the single one carrying the name), show the conflict, or
    /// create an own character. A non-generic name gets the name plus <paramref name="uniqueIds"/>; a generic name gets
    /// no ids, only a context name bound to the quest of <paramref name="lastLine"/>, and without a quest line nothing.
    /// </summary>
    public static GameVoiceNpcEditPlan PlanNpcEdit(string npcName, string languageCode, GameVoiceSpeakerResolution resolution,
        GameVoiceCharacterSet set, IReadOnlyList<uint> uniqueIds, StoryContext? lastLine)
    {
        var name = (npcName ?? "").Trim();
        if (resolution.CharacterId is { } resolved && set.Find(resolved) is { IsActive: true })
            return new(GameVoiceNpcEditAction.Open, resolved, name, null, Array.Empty<uint>(), null);
        if (resolution.Source == GameVoiceResolutionSource.Conflict)
            return new(GameVoiceNpcEditAction.ShowConflict, null, name, null, Array.Empty<uint>(), null);

        if (set.IsGenericName(name))
        {
            if (!IsQuestContext(lastLine))
                return new(GameVoiceNpcEditAction.NeedsLine, null, name, null, Array.Empty<uint>(), null);
            var context = new GameVoiceCharacterContextName { Name = name, Language = languageCode, QuestIds = new List<uint> { lastLine!.QuestId } };
            var display = string.Format(CultureInfo.InvariantCulture, "{0} #{1}", name, lastLine.QuestId);
            return new(GameVoiceNpcEditAction.Create, null, display, null, Array.Empty<uint>(), context);
        }

        var byName = set.ByName(name);
        if (byName.Count == 1 && !byName[0].Conflicted)
            return new(GameVoiceNpcEditAction.Open, byName[0].Character.Id, name, null, Array.Empty<uint>(), null);
        if (byName.Count > 1)
            return new(GameVoiceNpcEditAction.ShowConflict, null, name, null, Array.Empty<uint>(), null);
        return new(GameVoiceNpcEditAction.Create, null, name, name, uniqueIds, null);
    }

    /// <summary>Every key this helper and the two windows show (checked for DE/FR/JA by the tests).</summary>
    public static readonly IReadOnlyList<string> Keys = new[]
    {
        OptInHint, NeedsLineButton,
        "Hidden", "Own", "Base", "Base, changed", "Removed from the base", "Contained in the base (own copy)", "disabled",
        "{0} token(s)", "conflict", "warning",
        "Token {0} is in several game voice characters: {1}", "NPC id {0} is in several game voice characters: {1}",
        "Name {0} is in several game voice characters: {1}", "{0} is a generic name, use it as a context name ({1})",
        "Context name {0} needs a quest or a patch range ({1})", "Context name {0} overlaps in: {1}",
        "Empty game voice character (no NPC id, name, token or context name): {1}",
        "generic name, use a context name", "matches speakers only, owns no tokens", "ambiguous, matches speakers only, owns no tokens",
        "This game voice character no longer exists.", "This game voice character is hidden; reset it to the base first.",
        "An own game voice character has no base to reset to.", "Enter a value first.", "Not a valid NPC id.",
        "This is a generic name (e.g. ???): add it as a context name with a quest or a patch range instead.",
        "A context name needs a quest id or a patch range.", "Unknown language (DE, EN, FR, JA or empty).",
        "A patch is a 5-digit token such as 06100.", "A quest id starts at 65536.",
        "Game voice: checking...", "no tokens", "{0} (by NPC id): {1}", "{0} (by name): {1}", "{0} (by context name): {1}",
        "automatic: {0}", "none ({0} is disabled)", "conflict, no game voice", "off (the game-voice reference is turned off)", "none",
        "Game voice: {0}", "Open game voice character", "Create game voice character", "Show conflicting game voice characters",
        "No game voice", "{0} (derived)", "unassigned", "{0} clip(s)", "any language", "quests {0}", "from {0}", "until before {0}",
        "no split",
        // List window
        "Game voice characters", "Search name, id or token", "Display name of a new game voice character", "Create",
        "Export for the repo", "Open", "Remove", "Add",
        "No game voice characters found.", "Ignored tokens (nobody's game voice)", "Generic names (only usable as context names)",
        "No ignored tokens.", "No generic names.", "Generic name",
        "{0} game voice character(s) written to {1}: copy it over Echokraut/Resources/GameVoiceCharacters.json and commit.",
        "Drop own copies?",
        "The export contains {0} own game voice character(s). Drop them only once the export is part of the base file (embedded or remote); until then they would be lost.",
        "Drop own copies", "Keep", "Failed — see logs",
        // Detail window
        "Game voice character: {0}", "Character", "NPC ids", "Names", "Tokens", "Context names", "Splits",
        "Display name", "Save", "Comment", "Disabled (no game voice)", "Reset to base", "Delete", "Hide", "Drop own copy",
        "Id: {0} · {1}", "Conflicts: none", "Conflicts:", "Effective tokens: {0}", "Effective tokens: none",
        "Search NPC name", "No NPC ids.", "No matching NPCs.", "English: {0}", "New name", "No names.",
        "Search token, text or owner", "No tokens.", "No matching tokens.", "Assign", "Sample texts",
        "Name", "Language", "Any", "Quest ids (comma-separated)", "From patch", "Until before patch", "Use the current quest",
        "No context names.", "Speak a line of a quest first: the last line has no quest.",
        "Voice-actor splits per dub language: the first patch of each new actor, e.g. 06100.", "Set", "No split", "Back to base",
        "Patches", "Game voice characters...",
        // Automatic speakers, take over, token filter
        "automatic", "Take over", "Show all tokens", HiddenMatchesFormat, "Loading game-voice speakers...",
        "Game-voice speakers could not be loaded - see logs", "The game voice changed while taking over: undone.",
        "This name is generic and cannot be taken over.",
    };
}
