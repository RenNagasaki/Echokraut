using System;
using System.Collections.Generic;
using System.Linq;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional.GameVoice;
using Xunit;

namespace Echokraut.Tests;

public class GameVoiceCharacterEditsTests
{
    private static readonly DateTime T1 = new(2026, 12, 5, 20, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime T2 = T1.AddHours(1);

    private static readonly GameVoiceCharacterFile BaseFile = new()
    {
        GenericNames = new List<string> { "???" },
        IgnoredTokens = new List<GameVoiceCharacterIgnoredToken> { new() { Token = "NARRATOR" } },
        Characters = new List<GameVoiceCharacterEntry>
        {
            new()
            {
                Id = "lyse", DisplayName = "Lyse", Names = new List<string> { "Yda", "Lyse" },
                Tokens = new List<string> { "LYSENARRATION" },
                Splits = new List<GameVoiceCharacterSplit> { new() { Language = "DE", BoundaryPatches = new List<string> { "05000" } } },
            },
            new() { Id = "alphinaud", DisplayName = "Alphinaud", Names = new List<string> { "Alphinaud" } },
            new() { Id = "u-hooded-figure", DisplayName = "Hooded Figure", Names = new List<string> { "Hooded Figure" } },
        },
    };

    private static GameVoiceCharacterFoldResult Fold(GameVoiceCharacterEditsFile edits, GameVoiceCharacterOp op, DateTime? at = null) =>
        GameVoiceCharacterEdits.Fold(edits, GameVoiceCharacterMerge.Build(BaseFile, edits), op, at ?? T1);

    private static GameVoiceCharacterEditsFile FoldAll(params GameVoiceCharacterOp[] ops)
    {
        var edits = new GameVoiceCharacterEditsFile();
        foreach (var op in ops)
        {
            var result = Fold(edits, op);
            Assert.True(result.Result.Success, $"{op.Kind}: {result.Result.Error}");
            edits = result.Edits;
        }
        return edits;
    }

    private static GameVoiceCharacterSet Merged(GameVoiceCharacterEditsFile edits) => GameVoiceCharacterMerge.Build(BaseFile, edits);

    private static GameVoiceCharacterDelta Delta(GameVoiceCharacterEditsFile edits, string id) => Assert.Single(edits.Characters, d => d.Id == id);

    [Fact]
    public void SameOpTwice_GivesEqualEdits_AndUpdatedUtcOnlyOnTheChange()
    {
        var first = Fold(new GameVoiceCharacterEditsFile(), GameVoiceCharacterOp.AddName("lyse", "Lyse Hext"), T1);
        var second = Fold(first.Edits, GameVoiceCharacterOp.AddName("lyse", "lyse hext"), T2);

        Assert.True(first.Changed);
        Assert.False(second.Changed);
        Assert.Same(first.Edits, second.Edits);
        var delta = Delta(second.Edits, "lyse");
        Assert.Equal(new[] { "Lyse Hext" }, delta.Add.Names);
        Assert.Equal(T1, delta.UpdatedUtc);
    }

    [Fact]
    public void ChangingAnExistingDelta_MovesUpdatedUtc()
    {
        var first = Fold(new GameVoiceCharacterEditsFile(), GameVoiceCharacterOp.AddName("lyse", "Lyse Hext"), T1);
        var second = Fold(first.Edits, GameVoiceCharacterOp.AddNpcId("lyse", 1001), T2);

        Assert.True(second.Changed);
        Assert.Equal(T2, Delta(second.Edits, "lyse").UpdatedUtc);
        Assert.Equal(T1, Delta(first.Edits, "lyse").UpdatedUtc);
    }

    [Fact]
    public void AddToken_OwnedByABaseCharacter_MovesItAndRecordsTheRemoveOnTheBaseCharacter()
    {
        var edits = FoldAll(GameVoiceCharacterOp.AddToken("alphinaud", "LysenArration"));

        Assert.Equal(new[] { "lysenarration" }, Delta(edits, "lyse").Remove.Tokens);
        Assert.Equal(new[] { "lysenarration" }, Delta(edits, "alphinaud").Add.Tokens);
        Assert.Equal(T1, Delta(edits, "lyse").UpdatedUtc);
        var set = Merged(edits);
        Assert.Equal("alphinaud", set.ExplicitTokenOwners["lysenarration"]);
        Assert.Empty(set.Conflicts);
    }

    [Fact]
    public void AddToken_OwnedByAnOwnCharacter_TakesItOutOfItsAddList()
    {
        var created = Fold(new GameVoiceCharacterEditsFile(), GameVoiceCharacterOp.Create("Masked Man"));
        var id = created.Result.CreatedId!;
        var withToken = Fold(created.Edits, GameVoiceCharacterOp.AddToken(id, "MASKEDMAN")).Edits;

        var moved = Fold(withToken, GameVoiceCharacterOp.AddToken("lyse", "maskedman")).Edits;

        Assert.Empty(Delta(moved, id).Add.Tokens);
        Assert.Empty(Delta(moved, id).Remove.Tokens);
        Assert.Equal(new[] { "maskedman" }, Delta(moved, "lyse").Add.Tokens);
    }

    [Fact]
    public void AddAfterRemove_CancelsTheRemove_AndDropsTheEmptyDelta()
    {
        var removed = FoldAll(GameVoiceCharacterOp.RemoveName("lyse", "Yda"));
        Assert.Equal(new[] { "Yda" }, Delta(removed, "lyse").Remove.Names);

        var restored = Fold(removed, GameVoiceCharacterOp.AddName("lyse", "yda"));

        Assert.True(restored.Changed);
        Assert.Empty(restored.Edits.Characters);
        Assert.Equal(new[] { ("Yda", GameVoiceItemOrigin.Base), ("Lyse", GameVoiceItemOrigin.Base) },
            Merged(restored.Edits).Find("lyse")!.Names.Select(n => (n.Value, n.Origin)));
    }

    [Fact]
    public void RemoveAfterAdd_CancelsTheAdd()
    {
        var edits = FoldAll(GameVoiceCharacterOp.AddNpcId("lyse", 1001), GameVoiceCharacterOp.RemoveNpcId("lyse", 1001));

        Assert.Empty(edits.Characters);
    }

    [Fact]
    public void Create_UsesAPrefixedSlug_AndCountsUpOnCollisionWithOwnAndBaseIds()
    {
        var first = Fold(new GameVoiceCharacterEditsFile(), GameVoiceCharacterOp.Create("Lyse"));
        var second = Fold(first.Edits, GameVoiceCharacterOp.Create("Lyse"));
        var hooded = Fold(second.Edits, GameVoiceCharacterOp.Create("Hooded Figure"));

        Assert.Equal("u-lyse", first.Result.CreatedId);
        Assert.Equal("u-lyse-2", second.Result.CreatedId);
        Assert.Equal("u-hooded-figure-2", hooded.Result.CreatedId);
        var delta = Delta(hooded.Edits, "u-hooded-figure-2");
        Assert.True(delta.Created);
        Assert.Equal("Hooded Figure", delta.DisplayName);
        Assert.Equal(GameVoiceCharacterOrigin.Own, Merged(hooded.Edits).Find("u-lyse-2")!.Origin);
    }

    [Fact]
    public void DeleteOwnCharacter_RemovesItsDelta()
    {
        var created = Fold(new GameVoiceCharacterEditsFile(), GameVoiceCharacterOp.Create("Masked Man"));

        var deleted = Fold(created.Edits, GameVoiceCharacterOp.Delete("u-masked-man"));

        Assert.True(deleted.Changed);
        Assert.Empty(deleted.Edits.Characters);
    }

    [Fact]
    public void DeleteBaseCharacter_HidesIt_AndResetBringsItBack()
    {
        var deleted = FoldAll(GameVoiceCharacterOp.Delete("lyse"));
        Assert.True(Delta(deleted, "lyse").Deleted);
        Assert.Empty(Merged(deleted).ByName("Yda"));

        var reset = GameVoiceCharacterEdits.ResetToBase(deleted, Merged(deleted), "lyse", T2);

        Assert.True(reset.Result.Success);
        Assert.Empty(reset.Edits.Characters);
        Assert.Equal("lyse", Assert.Single(Merged(reset.Edits).ByName("Yda")).Character.Id);
    }

    [Fact]
    public void ResetToBase_OnAnOwnCharacter_IsRefusedAndChangesNothing()
    {
        var created = Fold(new GameVoiceCharacterEditsFile(), GameVoiceCharacterOp.Create("Masked Man")).Edits;

        var reset = GameVoiceCharacterEdits.ResetToBase(created, Merged(created), "u-masked-man", T2);

        Assert.Equal(GameVoiceCharacterOpError.ResetOwnCharacter, reset.Result.Error);
        Assert.False(reset.Changed);
        Assert.Same(created, reset.Edits);
    }

    [Fact]
    public void ResetToBase_OnABaseRemovedCharacter_DropsItsDelta()
    {
        var edits = new GameVoiceCharacterEditsFile
        {
            Characters = new List<GameVoiceCharacterDelta>
            {
                new() { Id = "gone", Add = new GameVoiceCharacterItems { Names = new List<string> { "Hythlodaeus" } } },
            },
        };
        Assert.Equal(GameVoiceCharacterOrigin.BaseRemoved, Merged(edits).Find("gone")!.Origin);

        var reset = GameVoiceCharacterEdits.ResetToBase(edits, Merged(edits), "gone", T2);

        Assert.True(reset.Changed);
        Assert.Empty(reset.Edits.Characters);
    }

    public static IEnumerable<object[]> RefusedOps() => new[]
    {
        new object[] { GameVoiceCharacterOp.AddName("lyse", "???"), GameVoiceCharacterOpError.GenericName },
        new object[] { GameVoiceCharacterOp.AddName("lyse", " - "), GameVoiceCharacterOpError.EmptyValue },
        new object[] { GameVoiceCharacterOp.AddToken("lyse", ""), GameVoiceCharacterOpError.EmptyValue },
        new object[] { GameVoiceCharacterOp.AddNpcId("lyse", 0), GameVoiceCharacterOpError.InvalidNpcId },
        new object[] { GameVoiceCharacterOp.AddName("nobody", "Lyse"), GameVoiceCharacterOpError.UnknownCharacter },
        new object[] { GameVoiceCharacterOp.Create("  "), GameVoiceCharacterOpError.EmptyValue },
        new object[] { GameVoiceCharacterOp.SetDisplayName("lyse", ""), GameVoiceCharacterOpError.EmptyValue },
        new object[]
        {
            GameVoiceCharacterOp.AddContextName("lyse", new GameVoiceCharacterContextName { Name = "???", Language = "DE" }),
            GameVoiceCharacterOpError.ContextNameWithoutCondition,
        },
        new object[]
        {
            GameVoiceCharacterOp.AddContextName("lyse", new GameVoiceCharacterContextName { Name = "???", Language = "XX", FromPatch = "06000" }),
            GameVoiceCharacterOpError.InvalidLanguage,
        },
        new object[]
        {
            GameVoiceCharacterOp.AddContextName("lyse", new GameVoiceCharacterContextName { Name = "???", QuestIds = new List<uint> { 12 } }),
            GameVoiceCharacterOpError.InvalidQuestId,
        },
        new object[]
        {
            GameVoiceCharacterOp.AddContextName("lyse", new GameVoiceCharacterContextName { Name = "???", FromPatch = "6.1" }),
            GameVoiceCharacterOpError.InvalidPatch,
        },
        new object[] { GameVoiceCharacterOp.SetSplit("lyse", "XX", new[] { "06100" }), GameVoiceCharacterOpError.InvalidLanguage },
        new object[] { GameVoiceCharacterOp.SetSplit("lyse", "DE", new[] { "06100", "06000" }), GameVoiceCharacterOpError.InvalidPatch },
        new object[] { GameVoiceCharacterOp.SetSplit("lyse", "DE", new[] { "0610" }), GameVoiceCharacterOpError.InvalidPatch },
        new object[] { GameVoiceCharacterOp.IgnoreToken("  "), GameVoiceCharacterOpError.EmptyValue },
    };

    [Theory]
    [MemberData(nameof(RefusedOps))]
    public void InvalidOp_IsRefusedWithItsErrorCode_AndChangesNothing(GameVoiceCharacterOp op, GameVoiceCharacterOpError expected)
    {
        var edits = new GameVoiceCharacterEditsFile();

        var result = Fold(edits, op);

        Assert.Equal(expected, result.Result.Error);
        Assert.False(result.Changed);
        Assert.Same(edits, result.Edits);
    }

    [Fact]
    public void OpOnAHiddenBaseCharacter_IsRefused()
    {
        var deleted = FoldAll(GameVoiceCharacterOp.Delete("lyse"));

        var result = Fold(deleted, GameVoiceCharacterOp.AddName("lyse", "Lyse Hext"));

        Assert.Equal(GameVoiceCharacterOpError.CharacterDeleted, result.Result.Error);
        Assert.Same(deleted, result.Edits);
    }

    [Fact]
    public void AddContextName_IsStoredCleaned_AndComparedAsATuple()
    {
        var edits = FoldAll(GameVoiceCharacterOp.AddContextName("lyse", new GameVoiceCharacterContextName
        {
            Name = " ??? ", Language = "de", QuestIds = new List<uint> { 70001, 69999, 69999 },
        }));
        var again = Fold(edits, GameVoiceCharacterOp.AddContextName("lyse", new GameVoiceCharacterContextName
        {
            Name = "???", Language = "DE", QuestIds = new List<uint> { 69999, 70001 },
        }));

        var stored = Assert.Single(Delta(edits, "lyse").Add.ContextNames);
        Assert.Equal("???", stored.Name);
        Assert.Equal("DE", stored.Language);
        Assert.Equal(new uint[] { 69999, 70001 }, stored.QuestIds);
        Assert.False(again.Changed);

        var removed = Fold(edits, GameVoiceCharacterOp.RemoveContextName("lyse", new GameVoiceCharacterContextName
        {
            Name = "???", Language = "de", QuestIds = new List<uint> { 70001, 69999 },
        }));
        Assert.Empty(removed.Edits.Characters);
    }

    [Fact]
    public void SetSplit_OverridesTheBase_EmptyMeansNone_ClearSplitGoesBack()
    {
        var set = FoldAll(GameVoiceCharacterOp.SetSplit("lyse", "de", new[] { "05500", "06100" }));
        Assert.Equal(new[] { "05500", "06100" }, Merged(set).Find("lyse")!.Splits.Single().Value.BoundaryPatches);
        Assert.Equal("DE", Delta(set, "lyse").Splits.Single().Language);

        var none = Fold(set, GameVoiceCharacterOp.SetSplit("lyse", "DE", Array.Empty<string>())).Edits;
        Assert.Empty(Merged(none).Find("lyse")!.Splits);

        var cleared = Fold(none, GameVoiceCharacterOp.ClearSplit("lyse", "DE")).Edits;
        Assert.Empty(cleared.Characters);
        Assert.Equal(new[] { "05000" }, Merged(cleared).Find("lyse")!.Splits.Single().Value.BoundaryPatches);
    }

    [Fact]
    public void UnignoreABaseToken_IsRecorded_AndIgnoringItAgainCancelsThat()
    {
        var unignored = FoldAll(GameVoiceCharacterOp.UnignoreToken("Narrator"));
        Assert.Equal(new[] { "narrator" }, unignored.RemoveIgnoredTokens);
        Assert.False(Merged(unignored).IsIgnoredToken("NARRATOR"));

        var again = Fold(unignored, GameVoiceCharacterOp.IgnoreToken("NARRATOR")).Edits;

        Assert.Empty(again.RemoveIgnoredTokens);
        Assert.Empty(again.AddIgnoredTokens);
        Assert.True(Merged(again).IsIgnoredToken("narrator"));
    }

    [Fact]
    public void AddGenericName_MakesItRefusedAsAPlainName()
    {
        var edits = FoldAll(GameVoiceCharacterOp.AddGenericName("Hooded Figure"));

        var result = Fold(edits, GameVoiceCharacterOp.AddName("alphinaud", "hooded figure"));

        Assert.Equal(new[] { "Hooded Figure" }, edits.AddGenericNames);
        Assert.Equal(GameVoiceCharacterOpError.GenericName, result.Result.Error);
    }

    [Fact]
    public void SetDisplayNameDisabledComment_ToTheCurrentValue_ChangesNothing()
    {
        var edits = new GameVoiceCharacterEditsFile();

        Assert.False(Fold(edits, GameVoiceCharacterOp.SetDisplayName("lyse", "Lyse")).Changed);
        Assert.False(Fold(edits, GameVoiceCharacterOp.SetDisabled("lyse", false)).Changed);
        Assert.False(Fold(edits, GameVoiceCharacterOp.SetComment("lyse", "")).Changed);

        var disabled = FoldAll(GameVoiceCharacterOp.SetDisabled("lyse", true));
        Assert.True(Delta(disabled, "lyse").Disabled);
        Assert.True(Merged(disabled).Find("lyse")!.Disabled);
    }

    [Fact]
    public void Fold_DoesNotMutateItsInput()
    {
        var edits = FoldAll(GameVoiceCharacterOp.AddName("lyse", "Lyse Hext"));

        Fold(edits, GameVoiceCharacterOp.AddNpcId("lyse", 1001));

        Assert.Empty(Delta(edits, "lyse").Add.NpcIds);
    }
}
