using System;
using System.Collections.Generic;
using System.Linq;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional.GameVoice;
using Xunit;

namespace Echokraut.Tests;

public class GameVoiceCharacterListViewTests
{
    private static GameVoiceCharacterEntry Entry(string id, string display, string[]? names = null, string[]? tokens = null, uint[]? npcIds = null) => new()
    {
        Id = id,
        DisplayName = display,
        Names = (names ?? Array.Empty<string>()).ToList(),
        Tokens = (tokens ?? Array.Empty<string>()).ToList(),
        NpcIds = (npcIds ?? Array.Empty<uint>()).ToList(),
    };

    private static GameVoiceCharacterFile Base(params GameVoiceCharacterEntry[] characters) => new()
    {
        GenericNames = new List<string> { "???" },
        IgnoredTokens = new List<GameVoiceCharacterIgnoredToken> { new() { Token = "NARRATOR" } },
        Characters = characters.ToList(),
    };

    private static GameVoiceCharacterEntry Lyse() => Entry("lyse", "Lyse", new[] { "Yda", "Lyse" }, new[] { "LYSENARRATION" }, new uint[] { 1001 });
    private static GameVoiceCharacterEntry Zenos() => Entry("zenos", "Zenos", new[] { "Zenos", "Zenos yae Galvus" });

    private static GameVoiceCharacterSet Set(GameVoiceCharacterFile baseFile, params GameVoiceCharacterDelta[] deltas) =>
        GameVoiceCharacterMerge.Build(baseFile, new GameVoiceCharacterEditsFile { Characters = deltas.ToList() });

    private static GameVoiceCharacterDelta OwnDelta(string id, string display, string[]? names = null, string[]? tokens = null) => new()
    {
        Id = id,
        Created = true,
        DisplayName = display,
        Add = new GameVoiceCharacterItems
        {
            Names = (names ?? Array.Empty<string>()).ToList(),
            Tokens = (tokens ?? Array.Empty<string>()).ToList(),
        },
    };

    private static GameVoiceSpeakerResolution Resolution(string? id, GameVoiceResolutionSource source, params string[] tokens) =>
        new(id, source, tokens);

    private static GameVoiceTokenInfo Token(string token, int clips, string[]? samples = null, string? explicitOwner = null,
        string? derivedOwner = null, string? autoOwner = null, bool ignored = false, GameVoiceCharacterConflictKind? conflict = null) =>
        new(token, clips, samples ?? Array.Empty<string>(), explicitOwner, derivedOwner, autoOwner, ignored, conflict);

    private static List<string> Ids(IEnumerable<GameVoiceCharacter> characters) => characters.Select(c => c.Id).ToList();

    // ── Filter ───────────────────────────────────────────────────────────────

    [Fact]
    public void Filter_EmptyQuery_AllSortedByDisplayNameIgnoringCase()
    {
        var set = Set(Base(Zenos(), Lyse(), Entry("alisaie", "alisaie")));
        Assert.Equal(new[] { "alisaie", "lyse", "zenos" }, Ids(GameVoiceCharacterListView.Filter(set.Characters, "  ")));
    }

    [Fact]
    public void Filter_MatchesDisplayNameNameTokenAndId()
    {
        var set = Set(Base(Zenos(), Lyse()), OwnDelta("u-hooded", "Hooded Figure"));
        Assert.Equal(new[] { "lyse" }, Ids(GameVoiceCharacterListView.Filter(set.Characters, "YDA")));
        Assert.Equal(new[] { "lyse" }, Ids(GameVoiceCharacterListView.Filter(set.Characters, "narration")));
        Assert.Equal(new[] { "zenos" }, Ids(GameVoiceCharacterListView.Filter(set.Characters, " galvus ")));
        Assert.Equal(new[] { "u-hooded" }, Ids(GameVoiceCharacterListView.Filter(set.Characters, "u-hoo")));
    }

    [Fact]
    public void Filter_NoMatch_IsEmpty()
        => Assert.Empty(GameVoiceCharacterListView.Filter(Set(Base(Lyse())).Characters, "Estinien"));

    [Fact]
    public void Filter_KeepsHiddenCharacters()
    {
        var set = Set(Base(Lyse()), new GameVoiceCharacterDelta { Id = "lyse", Deleted = true });
        Assert.Equal(new[] { "lyse" }, Ids(GameVoiceCharacterListView.Filter(set.Characters, "lyse")));
    }

    // ── Origin and row labels ────────────────────────────────────────────────

    [Fact]
    public void OriginText_PerOrigin()
    {
        var set = Set(Base(Lyse(), Zenos(), Entry("thancred", "Thancred", new[] { "Thancred" })),
            new GameVoiceCharacterDelta { Id = "zenos", Comment = "checked" },
            new GameVoiceCharacterDelta { Id = "thancred", Deleted = true },
            OwnDelta("u-hooded", "Hooded Figure", new[] { "Hooded Figure" }),
            new GameVoiceCharacterDelta { Id = "gone", DisplayName = "Gone", Add = new GameVoiceCharacterItems { Names = { "Gone" } } },
            OwnDelta("u-lyse", "Lyse copy", new[] { "Yda" }));

        Assert.Equal("Base", GameVoiceCharacterListView.OriginText(set.Find("lyse")!));
        Assert.Equal("Base, changed", GameVoiceCharacterListView.OriginText(set.Find("zenos")!));
        Assert.Equal("Hidden", GameVoiceCharacterListView.OriginText(set.Find("thancred")!));
        Assert.Equal("Own", GameVoiceCharacterListView.OriginText(set.Find("u-hooded")!));
        Assert.Equal("Removed from the base", GameVoiceCharacterListView.OriginText(set.Find("gone")!));
        Assert.Equal("Contained in the base (own copy)", GameVoiceCharacterListView.OriginText(set.Find("u-lyse")!));
    }

    [Fact]
    public void OriginText_DisabledIsAppended()
    {
        var set = Set(Base(Lyse()), new GameVoiceCharacterDelta { Id = "lyse", Disabled = true });
        Assert.Equal("Base, changed, disabled", GameVoiceCharacterListView.OriginText(set.Find("lyse")!));
    }

    [Fact]
    public void RowDetail_TokenCountOriginAndConflictMarker()
    {
        var set = Set(Base(Lyse(), Entry("alphinaud", "Alphinaud", tokens: new[] { "LYSENARRATION" })), OwnDelta("u-empty", "Empty"));

        Assert.Equal("1 token(s) · Base · conflict", GameVoiceCharacterListView.RowDetail(set.Find("lyse")!, set));
        Assert.Equal("0 token(s) · Own · warning", GameVoiceCharacterListView.RowDetail(set.Find("u-empty")!, set));
        var clean = Set(Base(Lyse()));
        Assert.Equal("1 token(s) · Base", GameVoiceCharacterListView.RowDetail(clean.Find("lyse")!, clean));
    }

    [Fact]
    public void ConflictText_NamesTheCharactersByDisplayName()
    {
        var set = Set(Base(Lyse(), Entry("alphinaud", "Alphinaud", tokens: new[] { "LYSENARRATION" })));
        var conflict = Assert.Single(GameVoiceCharacterListView.ConflictsOf(set, "alphinaud"));
        Assert.Equal("Token lysenarration is in several game voice characters: Lyse, Alphinaud",
            GameVoiceCharacterListView.ConflictText(conflict, set));
    }

    [Fact]
    public void ConflictsOf_OnlyFindingsOfThatCharacter()
    {
        var set = Set(Base(Lyse(), Entry("alphinaud", "Alphinaud", tokens: new[] { "LYSENARRATION" }), Zenos()));
        Assert.Empty(GameVoiceCharacterListView.ConflictsOf(set, "zenos"));
        Assert.Equal(GameVoiceCharacterConflictKind.TokenInTwo, Assert.Single(GameVoiceCharacterListView.ConflictsOf(set, "lyse")).Kind);
    }

    // ── Name ownership ───────────────────────────────────────────────────────

    [Fact]
    public void NameOwnership_NoIds_OwnsNoTokens()
        => Assert.Equal(GameVoiceNameOwnership.NoIds,
            GameVoiceCharacterListView.NameOwnership(Array.Empty<uint>(), new[] { new GameVoiceNpcInfo(5, "Yda", "Yda") }));

    [Fact]
    public void NameOwnership_OneEnglishNameAcrossRows_OwnsTokens()
    {
        var rows = new[] { new GameVoiceNpcInfo(1, "Yda", "Yda"), new GameVoiceNpcInfo(2, "Yda", "yda "), new GameVoiceNpcInfo(9, "Yda", "Papalymo") };
        Assert.Equal(GameVoiceNameOwnership.OwnsTokens, GameVoiceCharacterListView.NameOwnership(new uint[] { 1, 2 }, rows));
    }

    [Fact]
    public void NameOwnership_TwoEnglishNames_Ambiguous()
    {
        var rows = new[] { new GameVoiceNpcInfo(1, "Wache", "Guard"), new GameVoiceNpcInfo(2, "Wache", "Sentry") };
        Assert.Equal(GameVoiceNameOwnership.Ambiguous, GameVoiceCharacterListView.NameOwnership(new uint[] { 1, 2 }, rows));
    }

    [Fact]
    public void NameOwnership_IdsWithoutEnglishName_OwnsNoTokens()
        => Assert.Equal(GameVoiceNameOwnership.NoIds,
            GameVoiceCharacterListView.NameOwnership(new uint[] { 1 }, new[] { new GameVoiceNpcInfo(1, "???", "") }));

    [Fact]
    public void NameMark_GenericBeatsConflictBeatsOwnership()
    {
        Assert.Equal("generic name, use a context name", GameVoiceCharacterListView.NameMark(true, true, GameVoiceNameOwnership.NoIds));
        Assert.Equal("conflict", GameVoiceCharacterListView.NameMark(false, true, GameVoiceNameOwnership.NoIds));
        Assert.Equal("matches speakers only, owns no tokens", GameVoiceCharacterListView.NameMark(false, false, GameVoiceNameOwnership.NoIds));
        Assert.Equal("ambiguous, matches speakers only, owns no tokens",
            GameVoiceCharacterListView.NameMark(false, false, GameVoiceNameOwnership.Ambiguous));
        Assert.Equal("", GameVoiceCharacterListView.NameMark(false, false, GameVoiceNameOwnership.OwnsTokens));
        Assert.Equal("", GameVoiceCharacterListView.NameMark(false, false, GameVoiceNameOwnership.Unknown));
    }

    // ── Op errors and resolution ─────────────────────────────────────────────

    [Fact]
    public void OpErrorText_EveryErrorHasItsOwnText_NoneIsEmpty()
    {
        Assert.Equal("", GameVoiceCharacterListView.OpErrorText(GameVoiceCharacterOpError.None));
        var errors = Enum.GetValues<GameVoiceCharacterOpError>().Where(e => e != GameVoiceCharacterOpError.None).ToList();
        var texts = errors.Select(GameVoiceCharacterListView.OpErrorText).ToList();
        Assert.All(texts, t => Assert.Contains(t, GameVoiceCharacterListView.Keys));
        Assert.Equal(errors.Count, texts.Distinct().Count());
        Assert.Equal("A quest id starts at 65536.", GameVoiceCharacterListView.OpErrorText(GameVoiceCharacterOpError.InvalidQuestId));
    }

    [Fact]
    public void ResolutionText_PerSource()
    {
        var set = Set(Base(Lyse()));
        Assert.Equal("Game voice: checking...", GameVoiceCharacterListView.ResolutionText(null, set));
        Assert.Equal("Game voice: Lyse (by name): lysenarration, yda01",
            GameVoiceCharacterListView.ResolutionText(Resolution("lyse", GameVoiceResolutionSource.Name, "lysenarration", "yda01"), set));
        Assert.Equal("Game voice: Lyse (by NPC id): no tokens",
            GameVoiceCharacterListView.ResolutionText(Resolution("lyse", GameVoiceResolutionSource.NpcId), set));
        Assert.Equal("Game voice: automatic: alphinaud",
            GameVoiceCharacterListView.ResolutionText(Resolution(null, GameVoiceResolutionSource.Automatic, "alphinaud"), set));
        Assert.Equal("Game voice: none (Lyse is disabled)",
            GameVoiceCharacterListView.ResolutionText(Resolution("lyse", GameVoiceResolutionSource.Disabled), set));
        Assert.Equal("Game voice: conflict, no game voice",
            GameVoiceCharacterListView.ResolutionText(Resolution(null, GameVoiceResolutionSource.Conflict), set));
        Assert.Equal("Game voice: off (the game-voice reference is turned off)",
            GameVoiceCharacterListView.ResolutionText(Resolution(null, GameVoiceResolutionSource.Unavailable), set));
        Assert.Equal("Game voice: none", GameVoiceCharacterListView.ResolutionText(Resolution(null, GameVoiceResolutionSource.None), set));
    }

    // ── Tokens ───────────────────────────────────────────────────────────────

    [Fact]
    public void TokenOwnerText_IgnoredThenConflictThenExplicitThenDerivedThenAutomatic()
    {
        var set = Set(Base(Lyse()));
        Assert.Equal("No game voice", GameVoiceCharacterListView.TokenOwnerText(
            Token("t", 1, explicitOwner: "lyse", ignored: true, conflict: GameVoiceCharacterConflictKind.TokenInTwo), set));
        Assert.Equal("conflict", GameVoiceCharacterListView.TokenOwnerText(
            Token("t", 1, explicitOwner: "lyse", conflict: GameVoiceCharacterConflictKind.TokenInTwo), set));
        Assert.Equal("Lyse", GameVoiceCharacterListView.TokenOwnerText(Token("t", 1, explicitOwner: "lyse", derivedOwner: "x"), set));
        Assert.Equal("Lyse (derived)", GameVoiceCharacterListView.TokenOwnerText(Token("t", 1, derivedOwner: "lyse", autoOwner: "lyse"), set));
        Assert.Equal("automatic: alphinaud", GameVoiceCharacterListView.TokenOwnerText(Token("t", 1, autoOwner: "alphinaud"), set));
        Assert.Equal("unassigned", GameVoiceCharacterListView.TokenOwnerText(Token("t", 1), set));
    }

    [Fact]
    public void TokenDetail_ClipsOwnerAndFirstSampleOnOneLine()
    {
        var set = Set(Base(Lyse()));
        Assert.Equal("12 clip(s) · Lyse · Line one ...",
            GameVoiceCharacterListView.TokenDetail(Token("lysenarration", 12, new[] { "Line one\nand more", "second" }, explicitOwner: "lyse"), set));
        Assert.Equal("3 clip(s) · unassigned", GameVoiceCharacterListView.TokenDetail(Token("x", 3), set));
    }

    [Fact]
    public void FilterTokens_ByTokenSampleOrOwner_SortedByClipsThenToken()
    {
        var set = Set(Base(Lyse()));
        var tokens = new[]
        {
            Token("b-token", 5, new[] { "We ride for Ala Mhigo." }),
            Token("a-token", 5, new[] { "Nothing here." }, explicitOwner: "lyse"),
            Token("c-token", 9, new[] { "To Ala Mhigo!" }),
        };
        Assert.Equal(new[] { "c-token", "a-token", "b-token" }, GameVoiceCharacterListView.FilterTokens(tokens, "", set, showAll: true).Select(t => t.Token));
        Assert.Equal(new[] { "c-token", "b-token" }, GameVoiceCharacterListView.FilterTokens(tokens, "ala mhigo", set, showAll: true).Select(t => t.Token));
        Assert.Equal(new[] { "a-token" }, GameVoiceCharacterListView.FilterTokens(tokens, "LYSE", set, showAll: true).Select(t => t.Token));
        Assert.Empty(GameVoiceCharacterListView.FilterTokens(tokens, "garlemald", set, showAll: true));
    }

    [Fact]
    public void FilterTokens_ByDefault_OnlyUnassigned_ShowAllListsEveryOwnerKind()
    {
        var set = Set(Base(Lyse()));
        var tokens = new[]
        {
            Token("free", 4, new[] { "Free line." }),
            Token("explicit", 9, explicitOwner: "lyse"),
            Token("derived", 8, derivedOwner: "lyse", autoOwner: "lyse"),
            Token("auto", 7, autoOwner: "thancred"),
            Token("ignored", 6, ignored: true),
            Token("clash", 5, conflict: GameVoiceCharacterConflictKind.TokenInTwo),
            Token("free-too", 3, new[] { "Another line." }),
        };

        Assert.Equal(new[] { "free", "free-too" }, GameVoiceCharacterListView.FilterTokens(tokens, "", set, showAll: false).Select(t => t.Token));
        Assert.Equal(new[] { "explicit", "derived", "auto", "ignored", "clash", "free", "free-too" },
            GameVoiceCharacterListView.FilterTokens(tokens, "", set, showAll: true).Select(t => t.Token));
        Assert.Equal(new[] { "free-too" }, GameVoiceCharacterListView.FilterTokens(tokens, "another", set, showAll: false).Select(t => t.Token));
        Assert.Equal(new[] { "auto" }, GameVoiceCharacterListView.FilterTokens(tokens, "thancred", set, showAll: true).Select(t => t.Token));
        Assert.Equal(1, GameVoiceCharacterListView.HiddenAssignedMatches(tokens, "thancred", set));
        Assert.Equal(5, GameVoiceCharacterListView.HiddenAssignedMatches(tokens, "", set));
        Assert.Equal(0, GameVoiceCharacterListView.HiddenAssignedMatches(tokens, "another", set));
    }

    [Fact]
    public void HiddenMatchesPlaceholder_NamesTheCount()
    {
        Assert.Equal("No matching tokens.", GameVoiceCharacterListView.TokenPlaceholder(0));
        Assert.Equal("3 assigned token(s) match - tick \"Show all tokens\"", GameVoiceCharacterListView.TokenPlaceholder(3));
    }

    // ── Automatic speakers in the list window ─────────────────────────────────

    private static GameVoiceAutomaticSpeaker Auto(string owner, string english, string name, int clips, params string[] tokens) =>
        new(owner, english, name, tokens, clips);

    [Fact]
    public void CharacterRows_MergeCharactersAndAutomaticSpeakers_SortedByDisplayName()
    {
        var set = Set(Base(Zenos(), Lyse()));
        var automatic = new[] { Auto("alisaie", "Alisaie", "Alisaie", 120, "alisaie"), Auto("thancred", "Thancred", "Thancred", 300, "thancred", "thancrednarration") };

        var rows = GameVoiceCharacterListView.CharacterRows(set.Characters, automatic, "", set);

        Assert.Equal(new[] { "Alisaie", "Lyse", "Thancred", "Zenos" }, rows.Select(r => r.Text));
        Assert.Equal("2 token(s) · 300 clip(s) · automatic", rows[2].Detail);
        Assert.Equal(("Take over", "Open"), (rows[0].Button, rows[1].Button));
        Assert.Equal(new GameVoiceCharacterRowTag.Automatic(automatic[0]), rows[0].Tag);
        Assert.Equal(new GameVoiceCharacterRowTag.Character("lyse"), rows[1].Tag);
        Assert.Equal(new GameVoiceCharacterRowTag.Character("lyse"), GameVoiceCharacterListView.FirstCharacterRow(rows)!.Tag);
    }

    [Fact]
    public void CharacterRows_SearchFindsAutomaticSpeakersByNameOrToken()
    {
        var set = Set(Base(Lyse()));
        var automatic = new[] { Auto("thancred", "Thancred", "Thancred W.", 300, "thancred", "thancrednarration"), Auto("alisaie", "Alisaie", "Alisaie", 1, "alisaie") };

        Assert.Equal(new[] { "Thancred W." }, GameVoiceCharacterListView.CharacterRows(set.Characters, automatic, "NARRATION", set)
            .Where(r => r.Tag is GameVoiceCharacterRowTag.Automatic).Select(r => r.Text));
        Assert.Equal(new[] { "Thancred W." }, GameVoiceCharacterListView.CharacterRows(set.Characters, automatic, "thancred", set).Select(r => r.Text));
        Assert.Null(GameVoiceCharacterListView.FirstCharacterRow(GameVoiceCharacterListView.CharacterRows(set.Characters, automatic, "alisaie", set)));
    }

    [Fact]
    public void TakeOverPlan_CreatesWithClientNameEnglishNameAndIds()
    {
        var set = Set(Base(Lyse()));

        var plan = GameVoiceCharacterListView.TakeOverPlan(Auto("alisaie", "Alisaie", "Alisaie (DE)", 5, "alisaie"), set, new uint[] { 9, 4 });

        Assert.Equal((GameVoiceNpcEditAction.Create, "Alisaie (DE)", "Alisaie"), (plan.Action, plan.DisplayName, plan.PlainName));
        Assert.Equal(new[] { "AddName x Alisaie", "AddNpcId x 9", "AddNpcId x 4" },
            plan.OpsFor("x").Select(o => $"{o.Kind} {o.CharacterId} {(o.Kind == GameVoiceCharacterOpKind.AddName ? o.Text : o.NpcId.ToString())}"));
    }

    [Fact]
    public void TakeOverPlan_ExistingCharacterWithTheName_OpensIt_SeveralShowTheConflict_GenericIsRefused()
    {
        var set = Set(Base(Lyse(), Entry("yda2", "Yda 2", new[] { "Lyse" })));
        var setOne = Set(Base(Lyse()));

        Assert.Equal((GameVoiceNpcEditAction.Open, "lyse"),
            (GameVoiceCharacterListView.TakeOverPlan(Auto("yda", "Yda", "Yda", 1, "yda"), setOne, []) is var open ? (open.Action, open.CharacterId) : default));
        Assert.Equal(GameVoiceNpcEditAction.ShowConflict, GameVoiceCharacterListView.TakeOverPlan(Auto("lyse", "Lyse", "Lyse", 1, "lyse"), set, []).Action);
        Assert.Equal(GameVoiceNpcEditAction.Refused, GameVoiceCharacterListView.TakeOverPlan(Auto("x", "???", "???", 1, "x"), setOne, []).Action);
    }

    // ── Context names and splits ─────────────────────────────────────────────

    [Fact]
    public void ContextNameText_AllParts()
    {
        var full = new GameVoiceCharacterContextName { Name = "???", Language = "DE", QuestIds = { 69999, 70001 }, FromPatch = "06100", ToPatch = "07000" };
        Assert.Equal("??? · DE · quests 69999, 70001 · from 06100 · until before 07000", GameVoiceCharacterListView.ContextNameText(full));
        var anyLanguage = new GameVoiceCharacterContextName { Name = "Hooded Figure", FromPatch = "05000" };
        Assert.Equal("Hooded Figure · any language · from 05000", GameVoiceCharacterListView.ContextNameText(anyLanguage));
    }

    [Fact]
    public void SplitText_EffectiveSplitWithOrigin_OrNoSplit()
    {
        var lyse = Lyse();
        lyse.Splits.Add(new GameVoiceCharacterSplit { Language = "DE", BoundaryPatches = { "06100" } });
        var set = Set(Base(lyse), new GameVoiceCharacterDelta
        {
            Id = "lyse",
            Splits = { new GameVoiceCharacterSplit { Language = "FR", BoundaryPatches = { "05000", "06100" } } },
        });
        var c = set.Find("lyse")!;
        Assert.Equal("DE: 06100 (Base)", GameVoiceCharacterListView.SplitText(c, "DE"));
        Assert.Equal("FR: 05000, 06100 (Own)", GameVoiceCharacterListView.SplitText(c, "FR"));
        Assert.Equal("EN: no split", GameVoiceCharacterListView.SplitText(c, "EN"));
    }

    [Fact]
    public void ParseIds_SeparatorsDuplicatesAndInvalid()
    {
        Assert.Equal(new uint[] { 70001, 70002 }, GameVoiceCharacterListView.ParseIds(" 70001, 70002;70001 "));
        Assert.Empty(GameVoiceCharacterListView.ParseIds("")!);
        Assert.Null(GameVoiceCharacterListView.ParseIds("70001, abc"));
        Assert.Null(GameVoiceCharacterListView.ParseIds("-5"));
    }

    [Fact]
    public void ParsePatches_SplitsAndDropsDuplicates()
    {
        Assert.Equal(new[] { "05000", "06100" }, GameVoiceCharacterListView.ParsePatches("05000, 06100 05000"));
        Assert.Empty(GameVoiceCharacterListView.ParsePatches("  "));
    }

    [Fact]
    public void IsQuestContext_OnlyLineQuestSources()
    {
        Assert.True(GameVoiceCharacterListView.IsQuestContext(new StoryContext("T_VER600", StoryContextSource.LineQuest, 70001)));
        Assert.True(GameVoiceCharacterListView.IsQuestContext(new StoryContext("T_VER600", StoryContextSource.LineQuestNotAccepted, 70001)));
        Assert.False(GameVoiceCharacterListView.IsQuestContext(new StoryContext("T_VER600", StoryContextSource.AcceptedMainScenario, 70001)));
        Assert.False(GameVoiceCharacterListView.IsQuestContext(new StoryContext("T_VER600", StoryContextSource.Progress)));
        Assert.False(GameVoiceCharacterListView.IsQuestContext(new StoryContext("", StoryContextSource.LineQuest, 0)));
        Assert.False(GameVoiceCharacterListView.IsQuestContext(null));
    }

    // ── NPC edit button ──────────────────────────────────────────────────────

    [Fact]
    public void UniqueEnglishNameIds_AllKnownWithOneEnglishName()
    {
        var rows = new[] { new GameVoiceNpcInfo(30, "Alphinaud", "Alphinaud"), new GameVoiceNpcInfo(10, "Alphinaud", "alphinaud"), new GameVoiceNpcInfo(20, "Alphinaud", "Alphinaud") };
        Assert.Equal(new uint[] { 10, 20, 30 }, GameVoiceCharacterListView.UniqueEnglishNameIds(new uint[] { 30, 10, 20, 0 }, rows));
    }

    [Fact]
    public void UniqueEnglishNameIds_UnknownIdOrTwoNames_None()
    {
        var rows = new[] { new GameVoiceNpcInfo(1, "Wache", "Guard"), new GameVoiceNpcInfo(2, "Wache", "Sentry") };
        Assert.Empty(GameVoiceCharacterListView.UniqueEnglishNameIds(new uint[] { 1, 2 }, rows));
        Assert.Empty(GameVoiceCharacterListView.UniqueEnglishNameIds(new uint[] { 1, 3 }, rows));
        Assert.Empty(GameVoiceCharacterListView.UniqueEnglishNameIds(Array.Empty<uint>(), rows));
    }

    [Fact]
    public void PlanNpcEdit_ResolvedCharacter_Opens()
    {
        var set = Set(Base(Lyse()));
        var plan = GameVoiceCharacterListView.PlanNpcEdit("Yda", "EN", Resolution("lyse", GameVoiceResolutionSource.Name), set, new uint[] { 5 }, null);
        Assert.Equal(GameVoiceNpcEditAction.Open, plan.Action);
        Assert.Equal("lyse", plan.CharacterId);
    }

    [Fact]
    public void PlanNpcEdit_OptInOff_StillOpensTheCharacterCarryingTheName()
    {
        var set = Set(Base(Lyse()));
        var plan = GameVoiceCharacterListView.PlanNpcEdit("Yda", "DE", Resolution(null, GameVoiceResolutionSource.Unavailable), set, Array.Empty<uint>(), null);
        Assert.Equal(GameVoiceNpcEditAction.Open, plan.Action);
        Assert.Equal("lyse", plan.CharacterId);
    }

    [Fact]
    public void PlanNpcEdit_Conflict_ShowsTheConflict()
    {
        var set = Set(Base(Lyse()));
        var plan = GameVoiceCharacterListView.PlanNpcEdit("Yda", "EN", Resolution(null, GameVoiceResolutionSource.Conflict), set, Array.Empty<uint>(), null);
        Assert.Equal(GameVoiceNpcEditAction.ShowConflict, plan.Action);
        Assert.Null(plan.CharacterId);
    }

    [Fact]
    public void PlanNpcEdit_NewName_CreatesWithNameAndUniqueIds()
    {
        var set = Set(Base(Lyse()));
        var plan = GameVoiceCharacterListView.PlanNpcEdit(" Alphinaud ", "DE", Resolution(null, GameVoiceResolutionSource.Automatic, "alphinaud"), set,
            new uint[] { 1011, 1012 }, new StoryContext("T_VER600", StoryContextSource.LineQuest, 70001));

        Assert.Equal(GameVoiceNpcEditAction.Create, plan.Action);
        Assert.Equal("Alphinaud", plan.DisplayName);
        Assert.Equal(new[]
        {
            GameVoiceCharacterOp.AddName("u-alphinaud", "Alphinaud"),
            GameVoiceCharacterOp.AddNpcId("u-alphinaud", 1011),
            GameVoiceCharacterOp.AddNpcId("u-alphinaud", 1012),
        }, plan.OpsFor("u-alphinaud"));
    }

    [Fact]
    public void PlanNpcEdit_GenericNameWithQuestLine_OnlyAContextNameBoundToTheQuest()
    {
        var set = Set(Base(Lyse()));
        var plan = GameVoiceCharacterListView.PlanNpcEdit("???", "DE", Resolution(null, GameVoiceResolutionSource.None), set,
            new uint[] { 1011 }, new StoryContext("T_VER600", StoryContextSource.LineQuestNotAccepted, 70001));

        Assert.Equal(GameVoiceNpcEditAction.Create, plan.Action);
        Assert.Equal("??? #70001", plan.DisplayName);
        Assert.Empty(plan.NpcIds);
        var op = Assert.Single(plan.OpsFor("u-70001"));
        Assert.Equal(GameVoiceCharacterOpKind.AddContextName, op.Kind);
        Assert.Equal("???|DE|70001||", op.ContextName!.MatchKey());
    }

    [Fact]
    public void PlanNpcEdit_GenericNameWithoutQuestLine_NeedsALine()
    {
        var set = Set(Base(Lyse()));
        foreach (var line in new[] { null, new StoryContext("T_VER600", StoryContextSource.AcceptedMainScenario, 70001) })
        {
            var plan = GameVoiceCharacterListView.PlanNpcEdit("???", "DE", Resolution(null, GameVoiceResolutionSource.None), set, Array.Empty<uint>(), line);
            Assert.Equal(GameVoiceNpcEditAction.NeedsLine, plan.Action);
            Assert.Equal("Speak a line of this NPC first", GameVoiceCharacterListView.NpcEditButtonText(plan));
        }
    }

    [Fact]
    public void NpcEditButtonText_PerAction()
    {
        GameVoiceNpcEditPlan Plan(GameVoiceNpcEditAction action) => new(action, null, "x", null, Array.Empty<uint>(), null);
        Assert.Equal("Game voice: checking...", GameVoiceCharacterListView.NpcEditButtonText(null));
        Assert.Equal("Open game voice character", GameVoiceCharacterListView.NpcEditButtonText(Plan(GameVoiceNpcEditAction.Open)));
        Assert.Equal("Create game voice character", GameVoiceCharacterListView.NpcEditButtonText(Plan(GameVoiceNpcEditAction.Create)));
        Assert.Equal("Show conflicting game voice characters", GameVoiceCharacterListView.NpcEditButtonText(Plan(GameVoiceNpcEditAction.ShowConflict)));
    }

    // ── Localization ─────────────────────────────────────────────────────────

    [Fact]
    public void EveryKey_IsTranslated() => LocAssert.Translated(GameVoiceCharacterListView.Keys);
}
