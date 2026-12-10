using System;
using System.IO;
using System.Linq;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional.GameVoice;
using Echokraut.Services;
using Echotools.Logging.Services;
using Moq;
using Xunit;

namespace Echokraut.Tests;

public sealed class GameVoiceCharacterCreationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ek-gvc-create-" + Guid.NewGuid().ToString("N"));
    private readonly GameVoiceCharacterService _characters;

    public GameVoiceCharacterCreationTests()
    {
        Directory.CreateDirectory(_dir);
        _characters = new GameVoiceCharacterService(new Mock<ILogService>().Object, _dir, null, null);
    }

    public void Dispose()
    {
        _characters.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static GameVoiceNpcEditPlan Plan(string display, string? name, params uint[] ids) =>
        new(GameVoiceNpcEditAction.Create, null, display, name, ids, null);

    [Fact]
    public void Apply_CreatesTheCharacterWithTheNameAndIds()
    {
        var (id, error) = GameVoiceCharacterCreation.Apply(_characters, Plan("Alisaie (DE)", "Alisaie", 9, 4));

        var created = _characters.Current.Find(id!)!;
        Assert.Equal(GameVoiceCharacterOpError.None, error);
        Assert.Equal(("Alisaie (DE)", GameVoiceCharacterOrigin.Own), (created.DisplayName, created.Origin));
        Assert.Equal(new[] { "Alisaie" }, created.Names.Select(n => n.Value));
        Assert.Equal(new uint[] { 9, 4 }, created.NpcIds.Select(n => n.Value));
    }

    [Fact]
    public void Apply_RefusedOp_ReturnsItsError_AndTheCreatedId()
    {
        var (id, error) = GameVoiceCharacterCreation.Apply(_characters, Plan("Mystery", "???"));

        Assert.Equal(GameVoiceCharacterOpError.GenericName, error);
        Assert.NotNull(_characters.Current.Find(id!));
        Assert.Empty(_characters.Current.Find(id!)!.Names);
    }

    [Fact]
    public void Apply_EmptyDisplayName_CreatesNothing()
    {
        var before = _characters.Current.Characters.Count;

        var (id, error) = GameVoiceCharacterCreation.Apply(_characters, Plan("  ", "Alisaie"));

        Assert.Equal((null, GameVoiceCharacterOpError.EmptyValue), (id, error));
        Assert.Equal(before, _characters.Current.Characters.Count);
    }
}
