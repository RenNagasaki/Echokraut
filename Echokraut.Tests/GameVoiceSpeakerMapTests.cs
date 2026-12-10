using System;
using System.Collections.Generic;
using Echokraut.Helper.Functional.GameVoice;
using Xunit;

namespace Echokraut.Tests;

public class GameVoiceSpeakerMapTests
{
    private static readonly Dictionary<uint, string> Names = new()
    {
        [1] = "Y'shtola",
        [2] = "Y'shtola",       // second ENpcResident row of the same character
        [3] = "Alisaie",
        [4] = "Alisaie Leveilleur", // shares the first name with row 3, different full name
        [5] = "G'raha Tia",
        [6] = "Abelie",
        [7] = "Lyse",
        [8] = "Thancred",
    };

    private static readonly Dictionary<string, string> NoExplicit = new();
    private static readonly (string, string)[] NoDerived = Array.Empty<(string, string)>();

    private static GameVoiceSpeakerMap Automatic(params string[] tokens) =>
        GameVoiceSpeakerMap.Build(tokens, Names, NoExplicit, NoDerived, Array.Empty<string>());

    [Fact]
    public void ExactName_OwnsToken()
    {
        var map = Automatic("YSHTOLA");
        Assert.Equal(new[] { "yshtola" }, map.TokensFor(new[] { "Y'shtola" }));
        Assert.Equal("yshtola", map.OwnerOf("YSHTOLA"));
    }

    [Fact]
    public void SharedFirstName_TheExactFullNameOwnsTheToken()
    {
        // "ALISAIE" resolves to rows 3 and 4; row 3's full name IS the token, row 4 adds a surname →
        // the same NPC written out in full (live: "Estinien" / "Estinien Wyrmblood"): both speak with it.
        var map = Automatic("ALISAIE");
        Assert.Equal("alisaie", map.OwnerOf("ALISAIE"));
        Assert.Equal(new[] { "alisaie" }, map.TokensFor(new[] { "Alisaie" }));
        Assert.Equal(new[] { "alisaie" }, map.TokensFor(new[] { "Alisaie Leveilleur" }));
        Assert.Empty(map.AmbiguousTokens);
    }

    [Fact]
    public void SharedFirstNameWithoutExactFullName_IsOwnedByNobody()
    {
        var names = new Dictionary<uint, string> { [1] = "Alphinaud Leveilleur", [2] = "Alphinaud Senior" };
        var map = GameVoiceSpeakerMap.Build(new[] { "ALPHINAUD" }, names, NoExplicit, NoDerived, Array.Empty<string>());
        Assert.Null(map.OwnerOf("alphinaud"));
        Assert.Contains("alphinaud", map.AmbiguousTokens);
    }

    [Fact]
    public void NoPrefixMatch()
    {
        var map = Automatic("ABEL");
        Assert.Empty(map.TokensFor(new[] { "Abelie" }));
        Assert.Null(map.OwnerOf("ABEL"));
    }

    [Fact]
    public void ExplicitToken_IsExcludedFromAutomaticOwnership_ButOwnerOfReportsTheCharacter()
    {
        // THANCRED would belong to "Thancred" by name; the character "disguise" lists it explicitly.
        var map = GameVoiceSpeakerMap.Build(new[] { "THANCRED", "YSHTOLA" }, Names,
            new Dictionary<string, string> { ["thancred"] = "disguise" }, NoDerived, Array.Empty<string>());

        Assert.Equal("character:disguise", map.OwnerOf("thancred"));
        Assert.Empty(map.TokensFor(new[] { "Thancred" }));
        Assert.Null(map.EnglishOwnerOf("thancred"));
        Assert.Equal("yshtola", map.OwnerOf("yshtola"));
    }

    [Fact]
    public void IgnoredToken_IsOwnedByNobody_EvenWhenListedExplicitly()
    {
        var map = GameVoiceSpeakerMap.Build(new[] { "YSHTOLA", "THANCRED" }, Names,
            new Dictionary<string, string> { ["thancred"] = "thancred-char" }, NoDerived, new[] { "YSHTOLA", "thancred" });

        Assert.Null(map.OwnerOf("yshtola"));
        Assert.Null(map.OwnerOf("thancred"));
        Assert.Equal(new[] { "thancred", "yshtola" }, new SortedSet<string>(map.IgnoredTokens, StringComparer.Ordinal));
        Assert.Empty(map.TokensFor(new[] { "Y'shtola", "Thancred" }));
    }

    [Fact]
    public void DerivedName_GivesTheCharacterTheTokensOfThatEnglishName()
    {
        var map = GameVoiceSpeakerMap.Build(new[] { "LYSE", "YSHTOLA" }, Names, NoExplicit, new[] { ("Lyse", "lyse") }, Array.Empty<string>());

        Assert.Equal("character:lyse", map.OwnerOf("LYSE"));
        Assert.Equal("lyse", map.DerivedOwnerOf("LYSE"));
        Assert.Equal("lyse", map.EnglishOwnerOf("LYSE"));
        Assert.Equal(new[] { "lyse" }, map.DerivedTokensOf("lyse"));
        Assert.Equal(new[] { "lyse" }, map.TokensFor(new[] { "Lyse" }));
        Assert.Null(map.DerivedOwnerOf("YSHTOLA"));
    }

    [Fact]
    public void DerivedIntoTwoCharacters_IsAConflict_OwnedByNobody()
    {
        var map = GameVoiceSpeakerMap.Build(new[] { "LYSE" }, Names, NoExplicit, new[] { ("Lyse", "a"), ("Lyse", "b") }, Array.Empty<string>());

        Assert.Contains("lyse", map.ConflictTokens);
        Assert.Null(map.OwnerOf("lyse"));
        Assert.Null(map.DerivedOwnerOf("lyse"));
        Assert.Empty(map.DerivedTokensOf("a"));
        Assert.Empty(map.DerivedTokensOf("b"));
        Assert.Empty(map.TokensFor(new[] { "Lyse" }));
    }

    [Fact]
    public void ExplicitBeatsDerived_NoConflict()
    {
        // A derives LYSE through its name; B lists it explicitly: B owns it, A no longer has it.
        var map = GameVoiceSpeakerMap.Build(new[] { "LYSE" }, Names,
            new Dictionary<string, string> { ["lyse"] = "b" }, new[] { ("Lyse", "a") }, Array.Empty<string>());

        Assert.Equal("character:b", map.OwnerOf("lyse"));
        Assert.Empty(map.DerivedTokensOf("a"));
        Assert.Empty(map.ConflictTokens);
    }

    [Fact]
    public void ExplicitConflict_IsOwnedByNobody_AndNotAutomaticEither()
    {
        var map = GameVoiceSpeakerMap.Build(new[] { "THANCRED" }, Names, NoExplicit, NoDerived, Array.Empty<string>(), new[] { "THANCRED" });

        Assert.Null(map.OwnerOf("thancred"));
        Assert.Contains("thancred", map.ConflictTokens);
        Assert.Empty(map.TokensFor(new[] { "Thancred" }));
    }

    [Fact]
    public void DerivedLongerName_OfTheSameNpc_OwnsTheFirstNameToken()
    {
        // Estinien rule: "Alisaie Leveilleur" speaks with the token ALISAIE, so a character with that name derives it.
        var map = GameVoiceSpeakerMap.Build(new[] { "ALISAIE" }, Names, NoExplicit, new[] { ("Alisaie Leveilleur", "alisaie") },
            Array.Empty<string>());

        Assert.Equal(new[] { "alisaie" }, map.DerivedTokensOf("alisaie"));
        Assert.Equal("character:alisaie", map.OwnerOf("ALISAIE"));
    }
}
