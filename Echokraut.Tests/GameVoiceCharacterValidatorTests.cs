using System.Collections.Generic;
using System.Linq;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional.GameVoice;
using Xunit;

namespace Echokraut.Tests;

public class GameVoiceCharacterValidatorTests
{
    private static readonly string[] Generic = { "???" };

    private static GameVoiceCharacter Character(string id, string[]? names = null, string[]? tokens = null, uint[]? npcIds = null,
        GameVoiceCharacterContextName[]? contexts = null, bool deleted = false) => new()
    {
        Id = id,
        DisplayName = id,
        Origin = GameVoiceCharacterOrigin.Base,
        Deleted = deleted,
        Names = (names ?? new string[0]).Select(n => new GameVoiceCharacterItem<string>(n, GameVoiceItemOrigin.Base)).ToList(),
        Tokens = (tokens ?? new string[0]).Select(t => new GameVoiceCharacterItem<string>(t, GameVoiceItemOrigin.Base)).ToList(),
        NpcIds = (npcIds ?? new uint[0]).Select(i => new GameVoiceCharacterItem<uint>(i, GameVoiceItemOrigin.Base)).ToList(),
        ContextNames = (contexts ?? new GameVoiceCharacterContextName[0])
            .Select(c => new GameVoiceCharacterItem<GameVoiceCharacterContextName>(c, GameVoiceItemOrigin.Base)).ToList(),
    };

    private static GameVoiceCharacterContextName Context(string name, string language = "", uint[]? quests = null, string from = "", string to = "") =>
        new() { Name = name, Language = language, QuestIds = (quests ?? new uint[0]).ToList(), FromPatch = from, ToPatch = to };

    private static GameVoiceCharacterConflict Single(IReadOnlyList<GameVoiceCharacterConflict> conflicts, GameVoiceCharacterConflictKind kind) =>
        Assert.Single(conflicts, c => c.Kind == kind);

    [Fact]
    public void TokenInTwo_ListsBothCharacters()
    {
        var conflicts = GameVoiceCharacterValidator.Validate(new[]
        {
            Character("lyse", names: new[] { "Lyse" }, tokens: new[] { "lysenarration" }),
            Character("yda", names: new[] { "Yda" }, tokens: new[] { "lysenarration" }),
        }, Generic);

        var conflict = Assert.Single(conflicts);
        Assert.Equal(GameVoiceCharacterConflictKind.TokenInTwo, conflict.Kind);
        Assert.Equal("lysenarration", conflict.Value);
        Assert.Equal(new[] { "lyse", "yda" }, conflict.CharacterIds);
        Assert.False(conflict.IsWarning);
    }

    [Fact]
    public void NpcIdInTwo_ListsBothCharacters()
    {
        var conflicts = GameVoiceCharacterValidator.Validate(new[]
        {
            Character("a", npcIds: new uint[] { 1001, 1002 }),
            Character("b", npcIds: new uint[] { 1002 }),
        }, Generic);

        var conflict = Single(conflicts, GameVoiceCharacterConflictKind.NpcIdInTwo);
        Assert.Equal("1002", conflict.Value);
        Assert.Equal(new[] { "a", "b" }, conflict.CharacterIds);
        Assert.Single(conflicts);
    }

    [Fact]
    public void NameInTwo_ComparesNormalizedNames()
    {
        var conflicts = GameVoiceCharacterValidator.Validate(new[]
        {
            Character("a", names: new[] { "Y'shtola" }),
            Character("b", names: new[] { "yshtola" }),
        }, Generic);

        var conflict = Assert.Single(conflicts);
        Assert.Equal(GameVoiceCharacterConflictKind.NameInTwo, conflict.Kind);
        Assert.Equal("yshtola", conflict.Value);
    }

    [Fact]
    public void GenericName_AsPlainName_IsAnErrorPerCharacter_NotANameInTwo()
    {
        var conflicts = GameVoiceCharacterValidator.Validate(new[]
        {
            Character("a", names: new[] { "???", "Zenos" }),
            Character("b", names: new[] { "???", "Lyse" }),
        }, Generic);

        Assert.Equal(2, conflicts.Count);
        Assert.All(conflicts, c => Assert.Equal(GameVoiceCharacterConflictKind.GenericName, c.Kind));
        Assert.Equal(new[] { "a", "b" }, conflicts.Select(c => c.Items.Single().CharacterId));
        Assert.Equal("???", conflicts[0].Items.Single().ItemKey);
    }

    [Fact]
    public void ContextNameWithoutCondition_IsAnError()
    {
        var context = Context("???", "DE");
        var conflicts = GameVoiceCharacterValidator.Validate(new[] { Character("a", contexts: new[] { context }) }, Generic);

        var conflict = Assert.Single(conflicts);
        Assert.Equal(GameVoiceCharacterConflictKind.ContextNameWithoutCondition, conflict.Kind);
        Assert.Equal(new GameVoiceCharacterConflictItem("a", context.MatchKey()), conflict.Items.Single());
    }

    [Fact]
    public void ContextNameOverlap_SameNameOverlappingLanguageAndCondition()
    {
        var a = Context("???", "DE", quests: new uint[] { 69999 });
        var b = Context("???", "", from: "06000");
        var conflicts = GameVoiceCharacterValidator.Validate(new[]
        {
            Character("zenos", contexts: new[] { a }),
            Character("lyse", contexts: new[] { b }),
        }, Generic);

        var conflict = Assert.Single(conflicts);
        Assert.Equal(GameVoiceCharacterConflictKind.ContextNameOverlap, conflict.Kind);
        Assert.Equal(new[]
        {
            new GameVoiceCharacterConflictItem("zenos", a.MatchKey()),
            new GameVoiceCharacterConflictItem("lyse", b.MatchKey()),
        }, conflict.Items);
    }

    [Fact]
    public void ContextNames_InDifferentLanguages_DoNotOverlap()
    {
        var conflicts = GameVoiceCharacterValidator.Validate(new[]
        {
            Character("zenos", contexts: new[] { Context("???", "DE", quests: new uint[] { 69999 }) }),
            Character("lyse", contexts: new[] { Context("???", "EN", quests: new uint[] { 69999 }) }),
        }, Generic);

        Assert.Empty(conflicts);
    }

    [Theory]
    [InlineData(new uint[] { 69999 }, "", "", new uint[] { 70001 }, "", "", false)]
    [InlineData(new uint[] { 69999, 70001 }, "", "", new uint[] { 70001 }, "", "", true)]
    [InlineData(new uint[0], "05000", "06000", new uint[0], "06000", "", false)]
    [InlineData(new uint[0], "05000", "06000", new uint[0], "05900", "", true)]
    [InlineData(new uint[0], "", "06000", new uint[0], "", "05000", true)]
    [InlineData(new uint[0], "06100", "", new uint[0], "", "06100", false)]
    [InlineData(new uint[] { 69999 }, "", "", new uint[0], "06000", "", true)]
    public void ConditionsOverlap_QuestsAndHalfOpenPatchRanges(uint[] questsA, string fromA, string toA, uint[] questsB, string fromB,
        string toB, bool expected)
    {
        var a = Context("x", quests: questsA, from: fromA, to: toA);
        var b = Context("x", quests: questsB, from: fromB, to: toB);
        Assert.Equal(expected, GameVoiceCharacterValidator.ConditionsOverlap(a, b));
        Assert.Equal(expected, GameVoiceCharacterValidator.ConditionsOverlap(b, a));
    }

    [Fact]
    public void EmptyCharacter_IsOnlyAWarning()
    {
        var conflicts = GameVoiceCharacterValidator.Validate(new[] { Character("empty") }, Generic);

        var conflict = Assert.Single(conflicts);
        Assert.Equal(GameVoiceCharacterConflictKind.EmptyCharacter, conflict.Kind);
        Assert.True(conflict.IsWarning);
        Assert.Equal(new[] { "empty" }, conflict.CharacterIds);
    }

    [Fact]
    public void HiddenCharacters_AreNotValidated()
    {
        var conflicts = GameVoiceCharacterValidator.Validate(new[]
        {
            Character("lyse", tokens: new[] { "lysenarration" }, deleted: true),
            Character("yda", tokens: new[] { "lysenarration" }),
        }, Generic);

        Assert.Empty(conflicts);
    }
}
