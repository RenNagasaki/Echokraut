using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional.GameVoice;
using Echokraut.Services;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Services;
using Moq;
using Xunit;

namespace Echokraut.Tests;

/// <summary>The "Assign game voices" walk through the batch report (§11.5).</summary>
public sealed class GameVoiceAssignmentSessionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ek-gva-" + Guid.NewGuid().ToString("N"));
    private readonly GameVoiceCharacterService _characters;

    public GameVoiceAssignmentSessionTests()
    {
        Directory.CreateDirectory(_dir);
        _characters = new GameVoiceCharacterService(new Mock<ILogService>().Object, _dir, null, null);
    }

    public void Dispose()
    {
        _characters.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private static GameVoiceUnmatchedToken Entry(string token, params string[] suggestions) => new()
    {
        Token = token, Clips = 5, Samples = new List<string> { "a line" },
        Suggestions = suggestions.Select(s => new GameVoiceMatchCandidate(s, 0.9)).ToList(),
    };

    private static GameVoiceUnmatchedReport Report() => new()
    {
        Unmatched = { Entry("spheneyoung", "Sphene"), Entry("strangehooded"), Entry("iceheart", "Ysayle") },
        Ambiguous = { Entry("alphinaud", "Alphinaud Leveilleur") },
    };

    [Fact]
    public void Walk_Assign_Disable_Skip_Back_MoveThroughTheReport()
    {
        var s = new GameVoiceAssignmentSession(_characters, Report());
        Assert.Equal(("spheneyoung", "Sphene"), (s.Current!.Token, s.SuggestedName));

        Assert.True(s.Assign("Sphene"));
        Assert.True(s.Disable());
        s.Back();
        Assert.Equal("strangehooded", s.Current!.Token);
        s.Skip();
        Assert.Equal("alphinaud", s.Current!.Token);
        Assert.False(s.Assign("  "));
        s.Skip();
        Assert.Null(s.Current);

        Assert.Equal((1, 1, 3), (s.Assigned, s.Disabled, s.Index));
        Assert.True(_characters.Current.IsIgnoredToken("strangehooded"));
    }

    // ── On game-voice characters ──────────────────────────────────────────────

    private GameVoiceCharacter Character(string id) => _characters.Current.Find(id)!;

    [Fact]
    public void Characters_TokensACharacterListsOrIgnores_AreLeftOut()
    {
        // iceheart is listed by the embedded character "ysayle"; spheneyoung is ignored locally.
        _characters.Apply(GameVoiceCharacterOp.IgnoreToken("spheneyoung"));

        var s = new GameVoiceAssignmentSession(_characters, Report());

        Assert.Equal(2, s.Count);
        Assert.Equal("strangehooded", s.Current!.Token);
    }

    [Fact]
    public void Characters_Assign_ToTheCharacterWithThatName()
    {
        var s = new GameVoiceAssignmentSession(_characters, Report());

        Assert.True(s.Assign("Sphene"));

        Assert.Contains("spheneyoung", Character("sphene").Tokens.Select(t => t.Value));
        Assert.Equal(("strangehooded", 1), (s.Current!.Token, s.Assigned));
    }

    [Fact]
    public void Characters_Assign_ToTheOnlyCharacterWithThatDisplayName()
    {
        var id = _characters.Apply(GameVoiceCharacterOp.Create("Mystery Woman")).CreatedId!;
        var s = new GameVoiceAssignmentSession(_characters, Report());

        Assert.True(s.Assign("mystery woman"));

        Assert.Equal(new[] { "spheneyoung" }, Character(id).Tokens.Select(t => t.Value));
        Assert.Empty(Character(id).Names);
    }

    [Fact]
    public void Characters_Assign_UnknownName_CreatesAnOwnCharacter()
    {
        var s = new GameVoiceAssignmentSession(_characters, Report(), () => new DateTime(2026, 12, 5));

        Assert.True(s.Assign("Young Sphene"));

        var created = Character("u-young-sphene");
        Assert.Equal(GameVoiceCharacterOrigin.Own, created.Origin);
        Assert.Equal(new[] { "Young Sphene" }, created.Names.Select(n => n.Value));
        Assert.Equal(new[] { "spheneyoung" }, created.Tokens.Select(t => t.Value));
        Assert.Equal("assigned 2026-12-05, 5 clip(s)", created.Comment);
    }

    [Fact]
    public void Characters_Assign_GenericName_IsRefusedAndCreatesNothing()
    {
        var before = _characters.Current.Characters.Count;
        var s = new GameVoiceAssignmentSession(_characters, Report());

        Assert.False(s.Assign("???"));

        Assert.Equal((0, 0, before), (s.Index, s.Assigned, _characters.Current.Characters.Count));
    }

    [Fact]
    public void Characters_Assign_NameAlreadyInTwoCharacters_IsRefusedAndCreatesNothing()
    {
        foreach (var display in new[] { "Zephyr A", "Zephyr B" })
        {
            var id = _characters.Apply(GameVoiceCharacterOp.Create(display)).CreatedId!;
            _characters.Apply(GameVoiceCharacterOp.AddName(id, "Zephyr"));
        }
        var before = _characters.Current.Characters.Count;
        var s = new GameVoiceAssignmentSession(_characters, Report());

        Assert.False(s.Assign("Zephyr"));

        Assert.Equal((0, 0, before), (s.Index, s.Assigned, _characters.Current.Characters.Count));
        Assert.DoesNotContain(_characters.Current.Characters, c => c.Tokens.Any(t => t.Value == "spheneyoung"));
    }

    [Fact]
    public void Characters_Disable_IgnoresTheToken()
    {
        var s = new GameVoiceAssignmentSession(_characters, Report());

        Assert.True(s.Disable());

        Assert.True(_characters.Current.IsIgnoredToken("spheneyoung"));
        Assert.Equal((1, "strangehooded"), (s.Disabled, s.Current!.Token));
    }

    [Fact]
    public void Load_MissingOrBrokenFile_IsNull()
    {
        Assert.Null(GameVoiceAssignmentSession.Load(Path.Combine(_dir, "nope.json")));
        var broken = Path.Combine(_dir, "broken.json");
        File.WriteAllText(broken, "{ not json");
        Assert.Null(GameVoiceAssignmentSession.Load(broken));
    }
}
