using System.Linq;
using System.Text.Json;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Helper.Functional.GameVoice;
using Echokraut.Services;
using Xunit;

namespace Echokraut.Tests;

/// <summary>The embedded base <c>Resources/GameVoiceCharacters.json</c> as shipped.</summary>
public sealed class GameVoiceCharactersResourceTests
{
    private static GameVoiceCharacterFile Load()
    {
        using var stream = typeof(GameVoiceCharacterService).Assembly.GetManifestResourceStream(GameVoiceCharacterService.EmbeddedResource);
        Assert.NotNull(stream);
        return JsonSerializer.Deserialize<GameVoiceCharacterFile>(stream!, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }

    [Fact]
    public void Parses_InTheSupportedVersion_WithoutAnyConflict()
    {
        var file = Load();
        var set = GameVoiceCharacterMerge.Build(file, null);

        Assert.Equal(GameVoiceCharacterFile.SupportedVersion, file.Version);
        Assert.Empty(set.Conflicts);
        Assert.Equal(file.Characters.Count, file.Characters.Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public void Ids_FollowTheSlugRule_AndTokensAreNormalized()
    {
        foreach (var c in Load().Characters)
        {
            Assert.Equal(GameVoiceCharacterId.Slug(c.DisplayName), c.Id);
            Assert.All(c.Tokens, t => Assert.Equal(VoiceExtractKey.Normalize(t), t));
        }
    }

    [Fact]
    public void YshtolaHasTheGermanSplitAt6_1()
    {
        var yshtola = Load().Characters.Single(c => c.Id == "yshtola");

        var split = Assert.Single(yshtola.Splits);
        Assert.Equal("DE", split.Language);
        Assert.Equal(new[] { "06100" }, split.BoundaryPatches);
        Assert.Equal(new[] { "Y'shtola" }, yshtola.Names);
    }

    [Fact]
    public void Lyse_OwnsLysenarration_AndSpeaksAsYdaToo()
    {
        var lyse = Load().Characters.Single(c => c.Id == "lyse");

        Assert.Equal(new[] { "lysenarration" }, lyse.Tokens);
        Assert.Equal(new[] { "Yda", "Lyse" }, lyse.Names);
    }

    [Fact]
    public void QuestionMarks_AreAGenericName()
    {
        var set = GameVoiceCharacterMerge.Build(Load(), null);

        Assert.Equal(new[] { "???" }, Load().GenericNames);
        Assert.True(set.IsGenericName("???"));
    }

    [Fact]
    public void SeedCharacters_ZenosOwnsHisFirstNameToken_NanamoStaysNamesOnly()
    {
        var file = Load();
        var zenos = file.Characters.Single(c => c.Id == "zenos");
        var nanamo = file.Characters.Single(c => c.Id == "nanamo");

        Assert.Equal(new[] { "Zenos", "Zenos yae Galvus" }, zenos.Names);
        Assert.Equal(new[] { "Nanamo Ul Namo", "Nanamo" }, nanamo.Names);
        // "zenos" has no automatic owner: the first name matches several full names (E2E game-voice:seeds, 2026-12-06).
        Assert.Equal(new[] { "zenos" }, zenos.Tokens);
        Assert.Empty(nanamo.Tokens);
    }
}
