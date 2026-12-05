using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Echokraut.DataClasses;
using Echokraut.DataClasses.Database;
using Echokraut.Enums;
using Echokraut.Services;
using Echokraut.Services.SelfTest.E2e;
using Echokraut.Services.SelfTest.E2e.Stages;
using Echotools.Logging.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

/// <summary><see cref="E2eListSeed"/> against a real in-memory database and the real NPC cache: the rows are the result.</summary>
public sealed class E2eListSeedTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DatabaseService _db;
    private readonly NpcDataService _npcData;
    private readonly E2eListSeed _seed;
    private readonly E2eState _state = E2eStateStoreTests.State();
    private readonly E2eContext _ctx;

    public E2eListSeedTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var log = new Mock<ILogService>();
        _db = new DatabaseService(log.Object,
            new EchokrautDbContext(new DbContextOptionsBuilder<EchokrautDbContext>().UseSqlite(_connection).Options));
        var json = new Mock<IJsonDataService>();
        json.Setup(j => j.ModelGenderMap).Returns(new List<NpcGenderRaceMap>());
        _npcData = new NpcDataService(log.Object, _db, json.Object);
        _seed = new E2eListSeed(_db, _npcData, new Mock<IBackendService>().Object);
        _ctx = new E2eContext(_state, () => { }, _ => { });
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private List<CharacterEntity> Seeded() =>
        _db.GetAllCharacters().Where(c => c.Name.StartsWith("Echokraut Selftest ", StringComparison.Ordinal)).ToList();

    [Fact]
    public void Seed_WritesMoreThanOnePageOfEveryList_AndListsEveryNameFirst()
    {
        _seed.Seed(_ctx, ClientLanguage.German, "voice-a");

        var seeded = Seeded();
        Assert.Equal(E2eListSeed.Characters, seeded.Count);
        Assert.Equal(E2eListSeed.Characters, _npcData.MappedNpcs.Count(n => n.Name.StartsWith("Echokraut Selftest ", StringComparison.Ordinal)));
        var first = seeded.Single(c => c.Name == E2eListSeed.CharacterName(1));
        Assert.Equal(E2eListSeed.DetailClips, _db.GetVoiceClipsForCharacter(first.Id, 100000).Count);
        Assert.Equal(E2eListSeed.Phonetics, _npcData.GetPhoneticCorrections().Count(p => p.OriginalText.StartsWith(E2eListSeed.PhoneticPrefix, StringComparison.Ordinal)));
        Assert.Equal(E2eListSeed.Characters + E2eListSeed.Phonetics, _state.CreatedIds.Count);
        Assert.Contains(CleanupStage.CharacterPrefix + E2eListSeed.CharacterName(120), _state.CreatedIds);
        Assert.Contains(CleanupStage.PhoneticPrefix + E2eListSeed.PhoneticOriginal(110), _state.CreatedIds);
    }

    // UiStage expects these two at the ends of the detail window's clip list. The window sorts by text source,
    // timestamp, text (NativeVoiceClipDetailWindow.ShowVoiceClips); the seed writes one source in clip order.
    [Fact]
    public void Seed_FirstNpcClipsInTheDetailWindowOrder_StartAndEndWhereUiStageExpects()
    {
        _seed.Seed(_ctx, ClientLanguage.German, "voice-a");
        var first = Seeded().Single(c => c.Name == E2eListSeed.CharacterName(1));

        var texts = _db.GetVoiceClipsForCharacter(first.Id, 100000)
            .OrderBy(vc => vc.TextSource).ThenBy(vc => vc.Timestamp).ThenBy(vc => vc.OriginalText)
            .Select(vc => vc.OriginalText).ToList();

        Assert.Equal(("Echokraut Selftest 001 line 001.", "Echokraut Selftest 001 line 110."), UiStage.SeededClipRange);
        Assert.Equal(UiStage.SeededClipRange, (texts[0], texts[^1]));
    }

    [Fact]
    public void Seed_SplitsQuestTypes_AsCharactersOfTypeSays()
    {
        _seed.Seed(_ctx, ClientLanguage.German, "voice-a");

        Assert.Equal(40, E2eListSeed.CharactersOfType(QuestType.MSQ));
        Assert.Equal(40, _db.GetCharacterIdsWithQuestType((int)QuestType.MSQ).Count);
        Assert.Equal(40, _db.GetCharacterIdsWithQuestType((int)QuestType.SideQuest).Count);
        Assert.Empty(_db.GetCharacterIdsWithQuestType((int)QuestType.Event));
    }

    [Fact]
    public void Remove_LeavesNoSeedRow_KeepsOtherData_AndClearsTheIds()
    {
        var other = _db.UpsertCharacter(new CharacterEntity { Name = "Alphinaud", Race = (int)NpcRaces.Elezen, Gender = (int)Genders.Male, Language = (int)ClientLanguage.German });
        _npcData.UpsertPhoneticCorrection("Stadt", "Schtadt");
        _seed.Seed(_ctx, ClientLanguage.German, "voice-a");

        var left = _seed.Remove(_ctx);

        Assert.Empty(left);
        Assert.Empty(Seeded());
        Assert.DoesNotContain(_npcData.MappedNpcs, n => n.Name.StartsWith("Echokraut Selftest ", StringComparison.Ordinal));
        Assert.Equal(["Stadt"], _npcData.GetPhoneticCorrections().Select(p => p.OriginalText));
        Assert.NotNull(_db.FindCharacterById(other.Id));
        Assert.Empty(_state.CreatedIds);
    }
}
