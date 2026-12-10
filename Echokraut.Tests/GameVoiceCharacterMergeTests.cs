using System;
using System.Collections.Generic;
using System.Linq;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional.GameVoice;
using Xunit;

namespace Echokraut.Tests;

public class GameVoiceCharacterMergeTests
{
    private static GameVoiceCharacterFile Base(params GameVoiceCharacterEntry[] characters) => new()
    {
        GenericNames = new List<string> { "???" },
        IgnoredTokens = new List<GameVoiceCharacterIgnoredToken> { new() { Token = "NARRATOR" } },
        Characters = characters.ToList(),
    };

    private static GameVoiceCharacterEntry Lyse() => new()
    {
        Id = "lyse",
        DisplayName = "Lyse",
        NpcIds = new List<uint> { 1001 },
        Names = new List<string> { "Yda", "Lyse" },
        Tokens = new List<string> { "LYSENARRATION" },
        Splits = new List<GameVoiceCharacterSplit> { new() { Language = "DE", BoundaryPatches = new List<string> { "06100" }, Comment = "" } },
    };

    private static GameVoiceCharacterContextName QuestContext(string name, uint quest) =>
        new() { Name = name, QuestIds = new List<uint> { quest } };

    private static GameVoiceCharacterEditsFile Edits(params GameVoiceCharacterDelta[] deltas) => new() { Characters = deltas.ToList() };

    private static GameVoiceCharacterDelta Own(string id, string[]? names = null, string[]? tokens = null, uint[]? npcIds = null,
        GameVoiceCharacterContextName[]? contexts = null) => new()
    {
        Id = id,
        Created = true,
        DisplayName = id,
        Add = new GameVoiceCharacterItems
        {
            Names = (names ?? new string[0]).ToList(),
            Tokens = (tokens ?? new string[0]).ToList(),
            NpcIds = (npcIds ?? new uint[0]).ToList(),
            ContextNames = (contexts ?? new GameVoiceCharacterContextName[0]).ToList(),
        },
    };

    [Fact]
    public void BaseCharacterWithoutDelta_KeepsItsDataWithBaseOrigins()
    {
        var set = GameVoiceCharacterMerge.Build(Base(Lyse()), null);

        var lyse = Assert.Single(set.Characters);
        Assert.Equal(GameVoiceCharacterOrigin.Base, lyse.Origin);
        Assert.False(lyse.HasDelta);
        Assert.Equal(new[] { "Yda", "Lyse" }, lyse.Names.Select(n => n.Value));
        Assert.Equal(new[] { "lysenarration" }, lyse.Tokens.Select(t => t.Value));
        Assert.All(lyse.Names, n => Assert.Equal(GameVoiceItemOrigin.Base, n.Origin));
        Assert.Equal("06100", lyse.Splits.Single().Value.BoundaryPatches.Single());
        Assert.Equal("lyse", set.ExplicitTokenOwners["lysenarration"]);
        Assert.True(set.IsIgnoredToken("narrator"));
        Assert.True(set.IsGenericName("???"));
    }

    [Fact]
    public void DeltaOnBaseCharacter_StillAppliesAfterTheBaseChanged()
    {
        var edits = Edits(new GameVoiceCharacterDelta
        {
            Id = "lyse",
            Add = new GameVoiceCharacterItems { Names = new List<string> { "Lyse Hext" }, NpcIds = new List<uint> { 1002 } },
            Remove = new GameVoiceCharacterItems { Names = new List<string> { "Yda" } },
        });
        var newerBase = Lyse();
        newerBase.Names.Add("Lyse Hext");
        newerBase.Tokens.Add("YDA");

        var lyse = GameVoiceCharacterMerge.Build(Base(newerBase), edits).Find("lyse")!;

        Assert.Equal(GameVoiceCharacterOrigin.Base, lyse.Origin);
        Assert.Equal(new[] { ("Lyse", GameVoiceItemOrigin.Base), ("Lyse Hext", GameVoiceItemOrigin.Base) },
            lyse.Names.Select(n => (n.Value, n.Origin)));
        Assert.Equal(new[] { (1001u, GameVoiceItemOrigin.Base), (1002u, GameVoiceItemOrigin.Own) },
            lyse.NpcIds.Select(n => (n.Value, n.Origin)));
        Assert.Equal(new[] { "lysenarration", "yda" }, lyse.Tokens.Select(t => t.Value));
    }

    [Fact]
    public void DeltaForAnIdTheBaseNoLongerHas_IsBaseRemovedAndApplied()
    {
        var edits = Edits(new GameVoiceCharacterDelta
        {
            Id = "gone",
            Add = new GameVoiceCharacterItems { Names = new List<string> { "Hythlodaeus" } },
        });

        var set = GameVoiceCharacterMerge.Build(Base(Lyse()), edits);

        var gone = set.Find("gone")!;
        Assert.Equal(GameVoiceCharacterOrigin.BaseRemoved, gone.Origin);
        Assert.True(gone.IsActive);
        Assert.Equal("gone", Assert.Single(set.ByName("Hythlodaeus")).Character.Id);
    }

    [Fact]
    public void OwnCharacterFullyContainedInABaseCharacter_IsSupersededAndNotApplied()
    {
        var edits = Edits(Own("u-lyse", names: new[] { "lyse" }, tokens: new[] { "LysenArration" }, npcIds: new uint[] { 1001 }));

        var set = GameVoiceCharacterMerge.Build(Base(Lyse()), edits);

        var own = set.Find("u-lyse")!;
        Assert.Equal(GameVoiceCharacterOrigin.SupersededByBase, own.Origin);
        Assert.False(own.IsActive);
        Assert.Equal("lyse", Assert.Single(set.ByName("Lyse")).Character.Id);
        Assert.Empty(set.Conflicts);
    }

    [Fact]
    public void OwnCharacterWithAnExtraName_StaysOwnAndConflictsOnTheSharedName()
    {
        var edits = Edits(Own("u-lyse", names: new[] { "Lyse", "Lyse Hext" }));

        var set = GameVoiceCharacterMerge.Build(Base(Lyse()), edits);

        Assert.Equal(GameVoiceCharacterOrigin.Own, set.Find("u-lyse")!.Origin);
        var conflict = Assert.Single(set.Conflicts);
        Assert.Equal(GameVoiceCharacterConflictKind.NameInTwo, conflict.Kind);
        Assert.Equal(new[] { "lyse", "u-lyse" }, conflict.CharacterIds);
        Assert.All(set.ByName("Lyse"), h => Assert.True(h.Conflicted));
        Assert.Equal(new[] { "Yda" }, set.UsableNamesOf("lyse"));
        Assert.Equal(new[] { "Lyse Hext" }, set.UsableNamesOf("u-lyse"));
    }

    [Fact]
    public void ContextOnlyOwnCharacter_IsNeverSuperseded()
    {
        var baseLyse = Lyse();
        baseLyse.ContextNames.Add(QuestContext("Hooded Figure", 69999));
        var edits = Edits(Own("u-hooded", contexts: new[] { QuestContext("Hooded Figure", 69999) }));

        var set = GameVoiceCharacterMerge.Build(Base(baseLyse), edits);

        var own = set.Find("u-hooded")!;
        Assert.Equal(GameVoiceCharacterOrigin.Own, own.Origin);
        Assert.True(own.IsActive);
        Assert.Equal(new[] { "lyse", "u-hooded" }, set.ContextNamesFor("hoodedfigure", "DE").Select(h => h.Character.Id));
    }

    [Fact]
    public void CreatedDeltaForAnIdThatIsNowInTheBase_IsAppliedAsANormalDelta()
    {
        var edits = Edits(Own("lyse", names: new[] { "Lyse Hext" }));

        var set = GameVoiceCharacterMerge.Build(Base(Lyse()), edits);

        var lyse = Assert.Single(set.Characters);
        Assert.Equal(GameVoiceCharacterOrigin.Base, lyse.Origin);
        Assert.Equal(new[] { ("Yda", GameVoiceItemOrigin.Base), ("Lyse", GameVoiceItemOrigin.Base), ("Lyse Hext", GameVoiceItemOrigin.Own) },
            lyse.Names.Select(n => (n.Value, n.Origin)));
    }

    [Fact]
    public void DeletedBaseCharacter_IsListedButHiddenFromLookups()
    {
        var edits = Edits(new GameVoiceCharacterDelta { Id = "lyse", Deleted = true });

        var set = GameVoiceCharacterMerge.Build(Base(Lyse()), edits);

        Assert.True(set.Find("lyse")!.Deleted);
        Assert.Empty(set.ByName("Yda"));
        Assert.Empty(set.ByNpcId(1001));
        Assert.False(set.ExplicitTokenOwners.ContainsKey("lysenarration"));
        Assert.Empty(set.UsableTokensOf("lyse"));
    }

    [Fact]
    public void TokenInTwoCharacters_IsUnusableForBoth()
    {
        var edits = Edits(Own("u-yda", names: new[] { "Yda Hext" }, tokens: new[] { "lysenarration", "ydaonly" }));

        var set = GameVoiceCharacterMerge.Build(Base(Lyse()), edits);

        Assert.Empty(set.UsableTokensOf("lyse"));
        Assert.Equal(new[] { "ydaonly" }, set.UsableTokensOf("u-yda"));
        Assert.False(set.ExplicitTokenOwners.ContainsKey("lysenarration"));
        Assert.Equal("u-yda", set.ExplicitTokenOwners["ydaonly"]);
    }

    [Fact]
    public void IgnoredExplicitToken_HasNoOwner()
    {
        var edits = new GameVoiceCharacterEditsFile { AddIgnoredTokens = new List<string> { "LYSENARRATION" } };

        var set = GameVoiceCharacterMerge.Build(Base(Lyse()), edits);

        Assert.Empty(set.UsableTokensOf("lyse"));
        Assert.False(set.ExplicitTokenOwners.ContainsKey("lysenarration"));
        Assert.Equal(new[] { ("narrator", GameVoiceItemOrigin.Base), ("lysenarration", GameVoiceItemOrigin.Own) },
            set.IgnoredTokens.Select(t => (t.Value, t.Origin)));
    }

    [Fact]
    public void GenericNameEdits_AddAndRemoveOnTopOfTheBase()
    {
        var edits = new GameVoiceCharacterEditsFile
        {
            AddGenericNames = new List<string> { "Hooded Figure" },
            RemoveGenericNames = new List<string> { "???" },
        };

        var set = GameVoiceCharacterMerge.Build(Base(), edits);

        Assert.Equal(new[] { ("Hooded Figure", GameVoiceItemOrigin.Own) }, set.GenericNames.Select(g => (g.Value, g.Origin)));
        Assert.True(set.IsGenericName("hooded-figure"));
        Assert.False(set.IsGenericName("???"));
    }

    [Fact]
    public void SplitDelta_ReplacesTheBaseSplitOfItsLanguage_EmptyMeansNoSplit()
    {
        var replaced = GameVoiceCharacterMerge.Build(Base(Lyse()), Edits(new GameVoiceCharacterDelta
        {
            Id = "lyse",
            Splits = new List<GameVoiceCharacterSplit> { new() { Language = "DE", BoundaryPatches = new List<string> { "05500", "06100" } } },
        })).Find("lyse")!;
        var removed = GameVoiceCharacterMerge.Build(Base(Lyse()), Edits(new GameVoiceCharacterDelta
        {
            Id = "lyse",
            Splits = new List<GameVoiceCharacterSplit> { new() { Language = "DE" } },
        })).Find("lyse")!;

        var split = Assert.Single(replaced.Splits);
        Assert.Equal(GameVoiceItemOrigin.Own, split.Origin);
        Assert.Equal(new[] { "05500", "06100" }, split.Value.BoundaryPatches);
        Assert.Empty(removed.Splits);
    }

    [Fact]
    public void NullBaseAndEdits_GiveAnEmptySet()
    {
        var set = GameVoiceCharacterMerge.Build(null, null);

        Assert.Empty(set.Characters);
        Assert.Empty(set.Conflicts);
        Assert.Empty(set.GenericNames);
    }

    [Fact]
    public void IsContainedIn_ChecksEveryItemKind()
    {
        var own = Own("u-lyse", names: new[] { "Lyse" });
        own.Splits.Add(new GameVoiceCharacterSplit { Language = "DE", BoundaryPatches = new List<string> { "06000" } });

        Assert.False(GameVoiceCharacterMerge.IsContainedIn(own, Lyse()));
        own.Splits[0].BoundaryPatches = new List<string> { "06100" };
        Assert.True(GameVoiceCharacterMerge.IsContainedIn(own, Lyse()));
        own.Add.ContextNames.Add(QuestContext("???", 69999));
        Assert.False(GameVoiceCharacterMerge.IsContainedIn(own, Lyse()));
    }
}
