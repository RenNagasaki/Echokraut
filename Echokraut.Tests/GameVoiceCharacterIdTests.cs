using Echokraut.Helper.Functional.GameVoice;
using Xunit;

namespace Echokraut.Tests;

public class GameVoiceCharacterIdTests
{
    private const string JapaneseYshtola = "ヤ・シュトラ";

    [Theory]
    [InlineData("Y'shtola", "yshtola")]
    [InlineData("G'raha Tia", "graha-tia")]
    [InlineData("Zenos yae Galvus", "zenos-yae-galvus")]
    [InlineData("  Hooded   Figure!! ", "hooded-figure")]
    [InlineData("Gaïa", "gaia")]
    [InlineData("Y’shtola", "yshtola")]
    [InlineData("Nanamo Ul Namo", "nanamo-ul-namo")]
    [InlineData("???", "")]
    [InlineData("", "")]
    [InlineData(JapaneseYshtola, "")]
    public void Slug_FollowsTheIdRules(string displayName, string expected) =>
        Assert.Equal(expected, GameVoiceCharacterId.Slug(displayName));

    [Fact]
    public void NewBaseId_JapaneseName_GetsTheFirstFreeNumberedId()
    {
        Assert.Equal("c-1", GameVoiceCharacterId.NewBaseId(JapaneseYshtola, new string[0]));
        Assert.Equal("c-3", GameVoiceCharacterId.NewBaseId(JapaneseYshtola, new[] { "c-1", "c-2" }));
    }

    [Fact]
    public void NewBaseId_Collision_AppendsASuffix() =>
        Assert.Equal("yshtola-2", GameVoiceCharacterId.NewBaseId("Y'shtola", new[] { "yshtola" }));

    [Fact]
    public void NewUserId_PrefixesTheSlug() =>
        Assert.Equal("u-lyse", GameVoiceCharacterId.NewUserId("Lyse", new[] { "lyse" }));

    [Fact]
    public void NewUserId_Collision_CountsUpFromTwo()
    {
        Assert.Equal("u-lyse-2", GameVoiceCharacterId.NewUserId("Lyse", new[] { "u-lyse" }));
        Assert.Equal("u-lyse-3", GameVoiceCharacterId.NewUserId("Lyse", new[] { "u-lyse", "u-lyse-2" }));
    }

    [Fact]
    public void NewUserId_JapaneseName_GetsAPrefixedNumberedId() =>
        Assert.Equal("u-c-2", GameVoiceCharacterId.NewUserId(JapaneseYshtola, new[] { "u-c-1", "c-2" }));
}
