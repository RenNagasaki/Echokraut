using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Services;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Services;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace Echokraut.Tests;

/// <summary>
/// <see cref="GameVoiceCharacterService"/> on a temp config folder: the embedded
/// <c>GameVoiceCharacters.json</c> (character <c>lyse</c>), an injected remote fetch and the edits file.
/// </summary>
public sealed class GameVoiceCharacterServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 20, 0, 0, TimeSpan.Zero);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ek-gvc-" + Guid.NewGuid().ToString("N"));
    private readonly Mock<ILogService> _log = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly List<GameVoiceCharacterService> _created = new();

    public GameVoiceCharacterServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var s in _created) s.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private string EditsPath => Path.Combine(_dir, GameVoiceCharacterService.EditsFile);

    private GameVoiceCharacterService Create(string? remoteJson = null) =>
        Create(remoteJson == null ? null : Task.FromResult(remoteJson));

    private GameVoiceCharacterService Create(Task<string>? remoteFetch)
    {
        Func<string, CancellationToken, Task<string>>? fetch = remoteFetch == null ? null : (_, _) => remoteFetch;
        var svc = new GameVoiceCharacterService(_log.Object, _dir, remoteFetch == null ? null : "https://example.org/chars.json", fetch, _time);
        _created.Add(svc);
        return svc;
    }

    private static string RemoteJson(int version, string lyseDisplayName) => JsonSerializer.Serialize(new GameVoiceCharacterFile
    {
        Version = version,
        GenericNames = { "???" },
        Characters =
        {
            new GameVoiceCharacterEntry { Id = "lyse", DisplayName = lyseDisplayName, Names = { "Lyse" } },
            new GameVoiceCharacterEntry { Id = "remote-only", DisplayName = "Remote Only", Names = { "Remote Only" } },
        },
    });

    private GameVoiceCharacterEditsFile StoredEdits() =>
        JsonSerializer.Deserialize<GameVoiceCharacterEditsFile>(File.ReadAllText(EditsPath))!;

    [Fact]
    public void WithoutRemoteAndEdits_TheEmbeddedFileIsTheBase()
    {
        var lyse = Create().Current.Find("lyse")!;

        Assert.Equal(GameVoiceCharacterOrigin.Base, lyse.Origin);
        Assert.Equal(new[] { "Yda", "Lyse" }, lyse.Names.Select(n => n.Value));
        Assert.Equal(new[] { "lysenarration" }, lyse.Tokens.Select(t => t.Value));
        Assert.False(File.Exists(EditsPath));
    }

    [Fact]
    public async Task Remote_ReplacesTheEmbeddedBase_AndRaisesChanged()
    {
        var remote = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var svc = Create(remote.Task);
        var raised = 0;
        svc.Changed += () => raised++;

        remote.SetResult(RemoteJson(1, "Lyse (remote)"));
        await svc.RemoteLoad;

        Assert.Equal("Lyse (remote)", svc.Current.Find("lyse")!.DisplayName);
        Assert.NotNull(svc.Current.Find("remote-only"));
        Assert.Null(svc.Current.Find("zenos")); // embedded-only: whole-file replace
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task RemoteWithUnsupportedVersion_KeepsTheEmbeddedBase()
    {
        var svc = Create(RemoteJson(2, "Lyse (remote)"));

        await svc.RemoteLoad;

        Assert.Equal("Lyse", svc.Current.Find("lyse")!.DisplayName);
        Assert.Null(svc.Current.Find("remote-only"));
        Assert.NotNull(svc.Current.Find("zenos"));
    }

    [Fact]
    public async Task LocalEdits_ApplyOnTopOfTheRemoteBase()
    {
        Create().Apply(GameVoiceCharacterOp.SetDisplayName("lyse", "Lyse (local)"));

        var svc = Create(RemoteJson(1, "Lyse (remote)"));
        await svc.RemoteLoad;

        var lyse = svc.Current.Find("lyse")!;
        Assert.Equal("Lyse (local)", lyse.DisplayName);
        Assert.Equal(new[] { "Lyse" }, lyse.Names.Select(n => n.Value)); // the remote base's names
    }

    [Fact]
    public void Restart_KeepsTheEdits()
    {
        var first = Create();
        var created = first.Apply(GameVoiceCharacterOp.Create("Hooded Figure"));
        first.Apply(GameVoiceCharacterOp.AddToken(created.CreatedId!, "STRANGEHOODED"));

        var restarted = Create().Current.Find("u-hooded-figure")!;

        Assert.Equal("u-hooded-figure", created.CreatedId);
        Assert.Equal(GameVoiceCharacterOrigin.Own, restarted.Origin);
        Assert.Equal(new[] { "strangehooded" }, restarted.Tokens.Select(t => t.Value));
    }

    [Fact]
    public void Apply_SavesWithTheClock_AndARepeatedOpChangesNothing()
    {
        var svc = Create();
        var raised = 0;
        svc.Changed += () => raised++;

        svc.Apply(GameVoiceCharacterOp.AddName("lyse", "Lyse Hext"));
        var firstWrite = File.ReadAllText(EditsPath);
        _time.Advance(TimeSpan.FromMinutes(5));
        svc.Apply(GameVoiceCharacterOp.AddName("lyse", "Lyse Hext"));

        Assert.Equal(1, raised);
        Assert.Equal(firstWrite, File.ReadAllText(EditsPath));
        var delta = Assert.Single(StoredEdits().Characters);
        Assert.Equal(Now.UtcDateTime, delta.UpdatedUtc);
        Assert.Equal(new[] { "Lyse Hext" }, delta.Add.Names);
    }

    [Fact]
    public void ReloadEdits_PicksUpAReplacedFile_AndAMissingOneMeansNoEdits()
    {
        var other = Create();
        other.Apply(GameVoiceCharacterOp.SetDisplayName("lyse", "Lyse (other)"));
        var replaced = File.ReadAllText(EditsPath);
        var svc = Create();
        svc.Apply(GameVoiceCharacterOp.SetDisplayName("lyse", "Lyse (mine)"));
        var raised = 0;
        svc.Changed += () => raised++;

        File.WriteAllText(EditsPath, replaced);
        svc.ReloadEdits();
        var afterReplace = svc.Current.Find("lyse")!.DisplayName;
        File.Delete(EditsPath);
        svc.ReloadEdits();

        Assert.Equal(("Lyse (other)", "Lyse", 2), (afterReplace, svc.Current.Find("lyse")!.DisplayName, raised));
        Assert.False(File.Exists(EditsPath));
    }

    [Fact]
    public void Apply_LeavesNoTempFile()
    {
        Create().Apply(GameVoiceCharacterOp.IgnoreToken("NARRATOR"));

        Assert.Equal(new[] { GameVoiceCharacterService.EditsFile }, Directory.GetFiles(_dir).Select(Path.GetFileName));
        Assert.Equal(new[] { "narrator" }, StoredEdits().AddIgnoredTokens);
    }

    [Fact]
    public void ResetToBase_DropsTheDeltaOfABaseCharacter()
    {
        var svc = Create();
        svc.Apply(GameVoiceCharacterOp.SetDisplayName("lyse", "Somebody"));

        var result = svc.ResetToBase("lyse");

        Assert.True(result.Success);
        Assert.Equal("Lyse", svc.Current.Find("lyse")!.DisplayName);
        Assert.Empty(StoredEdits().Characters);
    }

    [Fact]
    public void ResetToBase_OnAnOwnCharacter_IsRefusedAndChangesNothing()
    {
        var svc = Create();
        var id = svc.Apply(GameVoiceCharacterOp.Create("Mine")).CreatedId!;
        var before = File.ReadAllText(EditsPath);

        var result = svc.ResetToBase(id);

        Assert.Equal(GameVoiceCharacterOpError.ResetOwnCharacter, result.Error);
        Assert.Equal(before, File.ReadAllText(EditsPath));
        Assert.NotNull(svc.Current.Find(id));
    }

    [Fact]
    public void CorruptEditsFile_IsMovedAside_AndTheServiceStillWorks()
    {
        File.WriteAllText(EditsPath, "{ not json");

        var svc = Create();
        var result = svc.Apply(GameVoiceCharacterOp.AddName("lyse", "Lyse Hext"));

        var backup = Path.Combine(_dir, GameVoiceCharacterService.EditsFile + ".broken-20261205T200000Z");
        Assert.Equal("{ not json", File.ReadAllText(backup));
        Assert.True(result.Success);
        Assert.Contains("Lyse Hext", svc.Current.Find("lyse")!.Names.Select(n => n.Value));
        Assert.Equal(new[] { "Lyse Hext" }, Assert.Single(StoredEdits().Characters).Add.Names);
        _log.Verify(l => l.Warning(It.IsAny<string>(), It.Is<string>(m => m.Contains(".broken-20261205T200000Z")), It.IsAny<EchoEventId>()));
    }

    [Fact]
    public void EditsFileOfANewerVersion_IsMovedAside_NotOverwritten()
    {
        File.WriteAllText(EditsPath, "{ \"version\": 2, \"characters\": [] }");

        Create().Apply(GameVoiceCharacterOp.IgnoreToken("NARRATOR"));

        Assert.Equal("{ \"version\": 2, \"characters\": [] }",
            File.ReadAllText(Path.Combine(_dir, GameVoiceCharacterService.EditsFile + ".broken-20261205T200000Z")));
        Assert.Equal(1, StoredEdits().Version);
    }

    [Fact]
    public void LegacyMappingFiles_AreNotedOnce_AndIgnored()
    {
        File.WriteAllText(Path.Combine(_dir, GameVoiceCharacterService.LegacyAliasFile),
            "{ \"version\": 1, \"aliases\": [ { \"ShortName\": \"LYSENARRATION\", \"Disabled\": true } ] }");

        var svc = Create();

        Assert.False(svc.Current.IsIgnoredToken("lysenarration"));
        _log.Verify(l => l.Info(It.IsAny<string>(), It.Is<string>(m => m.Contains(GameVoiceCharacterService.LegacyAliasFile)), It.IsAny<EchoEventId>()),
            Times.Once);
        _log.Verify(l => l.Info(It.IsAny<string>(), It.Is<string>(m => m.Contains(GameVoiceCharacterService.LegacySplitsFile)), It.IsAny<EchoEventId>()),
            Times.Never);
    }

    [Fact]
    public void ExportForRepo_WritesTheMergedSetSorted_AndStripsTheUserPrefix()
    {
        var svc = Create();
        var hooded = svc.Apply(GameVoiceCharacterOp.Create("Hooded Figure")).CreatedId!;
        svc.Apply(GameVoiceCharacterOp.AddToken(hooded, "STRANGEHOODED"));
        svc.Apply(GameVoiceCharacterOp.AddName(hooded, "Hooded Figure"));
        var ownLyse = svc.Apply(GameVoiceCharacterOp.Create("Lyse")).CreatedId!;       // u-lyse: "lyse" is a base id
        svc.Apply(GameVoiceCharacterOp.AddNpcId(ownLyse, 1234));
        svc.Apply(GameVoiceCharacterOp.Delete("zenos"));                               // hidden base character
        var path = Path.Combine(_dir, "harvest", "game_voice_characters_for_repo.json");

        var exported = svc.ExportForRepo(path);

        var ids = exported.Characters.Select(c => c.Id).ToList();
        Assert.Contains("hooded-figure", ids);
        Assert.Contains("u-lyse", ids);
        Assert.Contains("lyse", ids);
        Assert.DoesNotContain("zenos", ids);
        Assert.DoesNotContain(hooded, ids);
        Assert.Equal(ids.OrderBy(i => i, StringComparer.Ordinal), ids);
        var entry = exported.Characters.Single(c => c.Id == "hooded-figure");
        Assert.Equal(new[] { "strangehooded" }, entry.Tokens);
        Assert.Equal(new[] { "Hooded Figure" }, entry.Names);
        var onDisk = JsonSerializer.Deserialize<GameVoiceCharacterFile>(File.ReadAllText(path))!;
        Assert.Equal(ids, onDisk.Characters.Select(c => c.Id));
        Assert.Equal(new[] { "???" }, onDisk.GenericNames);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void OwnCharactersCoveredBy_ReportsOwnCharactersTheExportContains_ButNeverAContextOnlyOne()
    {
        var svc = Create();
        var hooded = svc.Apply(GameVoiceCharacterOp.Create("Hooded Figure")).CreatedId!;
        svc.Apply(GameVoiceCharacterOp.AddToken(hooded, "STRANGEHOODED"));
        var disguise = svc.Apply(GameVoiceCharacterOp.Create("Disguise")).CreatedId!;
        svc.Apply(GameVoiceCharacterOp.AddContextName(disguise,
            new GameVoiceCharacterContextName { Name = "???", QuestIds = { 70000 } }));
        var exported = svc.ExportForRepo(Path.Combine(_dir, "export.json"));
        var other = new GameVoiceCharacterFile { Characters = { new GameVoiceCharacterEntry { Id = "x", Tokens = { "somethingelse" } } } };

        Assert.Equal(new[] { hooded }, svc.OwnCharactersCoveredBy(exported));
        Assert.Empty(svc.OwnCharactersCoveredBy(other));
    }
}
