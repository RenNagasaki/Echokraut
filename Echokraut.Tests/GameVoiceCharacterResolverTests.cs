using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional.GameVoice;
using Xunit;

namespace Echokraut.Tests;

public class GameVoiceCharacterResolverTests
{
    private static readonly Func<string, string, bool> IsReached = (token, patchKey) => string.CompareOrdinal(patchKey, token) >= 0;

    private static GameVoiceCharacterEntry Entry(string id, string[]? names = null, uint[]? npcIds = null,
        GameVoiceCharacterContextName[]? contexts = null, bool disabled = false) => new()
    {
        Id = id,
        DisplayName = id,
        Names = (names ?? new string[0]).ToList(),
        NpcIds = (npcIds ?? new uint[0]).ToList(),
        ContextNames = (contexts ?? new GameVoiceCharacterContextName[0]).ToList(),
        Disabled = disabled,
    };

    private static GameVoiceCharacterContextName Context(string name, uint[]? quests = null, string from = "", string to = "", string language = "") =>
        new() { Name = name, Language = language, QuestIds = (quests ?? new uint[0]).ToList(), FromPatch = from, ToPatch = to };

    private static GameVoiceCharacterSet Set(GameVoiceCharacterEditsFile? edits, params GameVoiceCharacterEntry[] entries) =>
        GameVoiceCharacterMerge.Build(new GameVoiceCharacterFile { GenericNames = new List<string> { "???" }, Characters = entries.ToList() }, edits);

    private static readonly GameVoiceCharacterSet Standard = Set(null,
        Entry("lyse", names: new[] { "Yda", "Lyse" }, npcIds: new uint[] { 1001 }),
        Entry("zenos", names: new[] { "Zenos" }, npcIds: new uint[] { 2002 }, contexts: new[] { Context("???", quests: new uint[] { 69999 }) }),
        Entry("hooded", contexts: new[] { Context("Hooded Figure", from: "06000", to: "06100", language: "EN") }),
        Entry("minfilia", names: new[] { "Minfilia" }, disabled: true));

    private static GameVoiceCharacterMatch Resolve(GameVoiceCharacterSet set, string speaker, uint[]? ids = null, string[]? englishNames = null,
        StoryContext? context = null, ClientLanguage language = ClientLanguage.English) =>
        GameVoiceCharacterResolver.Resolve(set, speaker, language, ids ?? new uint[0], englishNames ?? new string[0],
            new Lazy<StoryContext?>(() => context), IsReached);

    [Fact]
    public void NpcId_BeatsName()
    {
        Assert.Equal(new GameVoiceCharacterMatch("lyse", GameVoiceResolutionSource.NpcId), Resolve(Standard, "Zenos", ids: new uint[] { 1001 }));
    }

    [Fact]
    public void Name_IsMatchedNormalized_InAnyClientLanguage()
    {
        Assert.Equal(new GameVoiceCharacterMatch("lyse", GameVoiceResolutionSource.Name),
            Resolve(Standard, "YDA", language: ClientLanguage.German));
    }

    [Fact]
    public void EnglishNameOfTheIds_MatchesWhenTheSpeakerNameDoesNot()
    {
        Assert.Equal(new GameVoiceCharacterMatch("lyse", GameVoiceResolutionSource.Name),
            Resolve(Standard, "Lyse Hext", ids: new uint[] { 3003 }, englishNames: new[] { "Lyse" }));
    }

    [Fact]
    public void Name_BeatsContextName_WithoutComputingTheContext()
    {
        var set = Set(null,
            Entry("lyse", names: new[] { "Lyse" }),
            Entry("masked", contexts: new[] { Context("Lyse", quests: new uint[] { 69999 }) }));
        var context = new Lazy<StoryContext?>(() => new StoryContext("06050", StoryContextSource.LineQuest, 69999));

        var match = GameVoiceCharacterResolver.Resolve(set, "Lyse", ClientLanguage.English, new uint[0], new string[0], context, IsReached);

        Assert.Equal(new GameVoiceCharacterMatch("lyse", GameVoiceResolutionSource.Name), match);
        Assert.False(context.IsValueCreated);
    }

    [Fact]
    public void IdsOfTwoCharacters_AreAConflict()
    {
        Assert.Equal(GameVoiceCharacterMatch.Conflict, Resolve(Standard, "Lyse", ids: new uint[] { 1001, 2002 }));
    }

    [Fact]
    public void NamesOfTwoCharacters_AreAConflict()
    {
        Assert.Equal(GameVoiceCharacterMatch.Conflict, Resolve(Standard, "Lyse", englishNames: new[] { "Zenos" }));
    }

    [Fact]
    public void ContextNamesOfTwoCharacters_AreAConflict()
    {
        var set = Set(null,
            Entry("zenos", contexts: new[] { Context("???", quests: new uint[] { 69999 }) }),
            Entry("lyse", contexts: new[] { Context("???", from: "06000") }));

        Assert.Equal(GameVoiceCharacterMatch.Conflict,
            Resolve(set, "???", context: new StoryContext("06050", StoryContextSource.LineQuest, 69999)));
    }

    [Fact]
    public void ConflictingName_StopsResolution_EvenWhenALaterStepWouldMatch()
    {
        var set = Set(null,
            Entry("alphinaud", names: new[] { "Alphinaud" }),
            Entry("u-alphinaud", names: new[] { "Alphinaud" }),
            Entry("disguise", contexts: new[] { Context("Alphinaud", quests: new uint[] { 69999 }) }));
        var context = new Lazy<StoryContext?>(() => new StoryContext("06050", StoryContextSource.LineQuest, 69999));

        var match = GameVoiceCharacterResolver.Resolve(set, "Alphinaud", ClientLanguage.English, new uint[0], new[] { "Alphinaud" }, context,
            IsReached);

        Assert.Equal(GameVoiceCharacterMatch.Conflict, match);
        Assert.False(context.IsValueCreated);
    }

    [Fact]
    public void DisabledCharacter_ResolvesAsDisabled()
    {
        Assert.Equal(new GameVoiceCharacterMatch("minfilia", GameVoiceResolutionSource.Disabled), Resolve(Standard, "Minfilia"));
    }

    [Fact]
    public void HiddenBaseCharacter_IsNoCandidate()
    {
        var edits = new GameVoiceCharacterEditsFile { Characters = new List<GameVoiceCharacterDelta> { new() { Id = "lyse", Deleted = true } } };
        var set = GameVoiceCharacterMerge.Build(new GameVoiceCharacterFile
        {
            Characters = new List<GameVoiceCharacterEntry> { Entry("lyse", names: new[] { "Lyse" }, npcIds: new uint[] { 1001 }) },
        }, edits);

        Assert.Equal(GameVoiceCharacterMatch.None, Resolve(set, "Lyse", ids: new uint[] { 1001 }));
    }

    [Fact]
    public void GenericSpeakerName_NeverMatchesAPlainName()
    {
        var set = Set(null, Entry("broken", names: new[] { "???" }));

        Assert.Equal(GameVoiceCharacterMatch.None, Resolve(set, "???", englishNames: new[] { "???" }));
    }

    [Theory]
    [InlineData(StoryContextSource.LineQuest, 69999u, "zenos")]
    [InlineData(StoryContextSource.LineQuestNotAccepted, 69999u, "zenos")]
    [InlineData(StoryContextSource.LineQuest, 70001u, null)]
    [InlineData(StoryContextSource.AcceptedMainScenario, 69999u, null)]
    [InlineData(StoryContextSource.Progress, 69999u, null)]
    public void QuestContextName_MatchesOnlyALineOfThatQuest(StoryContextSource source, uint questId, string? expected)
    {
        var match = Resolve(Standard, "???", context: new StoryContext("06050", source, questId));

        Assert.Equal(expected, match.CharacterId);
        Assert.Equal(expected == null ? GameVoiceResolutionSource.None : GameVoiceResolutionSource.ContextName, match.Source);
    }

    [Fact]
    public void ContextName_WithoutStoryContext_DoesNotMatch()
    {
        Assert.Equal(GameVoiceCharacterMatch.None, Resolve(Standard, "???", context: null));
    }

    [Theory]
    [InlineData("05999", false)]
    [InlineData("06000", true)]
    [InlineData("06099", true)]
    [InlineData("06100", false)]
    public void PatchRangeContextName_IncludesFromAndExcludesTo(string patchKey, bool matches)
    {
        var match = Resolve(Standard, "Hooded Figure", context: new StoryContext(patchKey, StoryContextSource.Progress));

        Assert.Equal(matches ? new GameVoiceCharacterMatch("hooded", GameVoiceResolutionSource.ContextName) : GameVoiceCharacterMatch.None, match);
    }

    [Fact]
    public void ContextNameOfAnotherLanguage_DoesNotMatch()
    {
        Assert.Equal(GameVoiceCharacterMatch.None, Resolve(Standard, "Hooded Figure", language: ClientLanguage.German,
            context: new StoryContext("06050", StoryContextSource.Progress)));
    }

    [Fact]
    public void EmptyPatchKey_NeverSatisfiesAFromPatch()
    {
        var withFrom = Context("Hooded Figure", from: "06000");
        var withTo = Context("Hooded Figure", to: "06100");
        var beforeVoiced = new StoryContext("", StoryContextSource.Progress);

        Assert.False(GameVoiceCharacterResolver.ContextMatches(withFrom, beforeVoiced, (_, _) => true));
        Assert.True(GameVoiceCharacterResolver.ContextMatches(withTo, beforeVoiced, (_, _) => true));
    }

    [Theory]
    [InlineData(ClientLanguage.German, "DE")]
    [InlineData(ClientLanguage.English, "EN")]
    [InlineData(ClientLanguage.French, "FR")]
    [InlineData(ClientLanguage.Japanese, "JA")]
    public void LanguageCode_MatchesTheContextNameAndSplitCodes(ClientLanguage language, string expected) =>
        Assert.Equal(expected, GameVoiceCharacterResolver.LanguageCode(language));
}
