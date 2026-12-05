using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.DataClasses.Database;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Echokraut.Services;
using Echokraut.Tests.SelfTest;
using Echotools.Logging.DataClasses;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Echokraut.Tests;

/// <summary>
/// Generation in the Voice Clip Manager: the reason a clip was not generated reaches the caller, and
/// a clip that gave way to a live line is retried instead of saved. Real in-memory DB; the backend
/// (HTTP) and the audio file writer (disk) are the mocked boundaries.
/// </summary>
public sealed class VoiceClipManagerServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DatabaseService _db;
    private readonly Mock<IBackendService> _backend = new();
    private readonly Mock<IAudioFileService> _audioFiles = new();
    private readonly Mock<INpcDataService> _npcData = new();
    private readonly Mock<IGameObjectService> _gameObjects = new();
    private readonly Configuration _config = new() { BackendSelection = TTSBackends.EchokrauTTS };
    private readonly List<byte[]> _written = new();
    private readonly VoiceClipManagerService _sut;

    public VoiceClipManagerServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var log = SelfTestFixtures.Log();
        _db = new DatabaseService(log.Object,
            new EchokrautDbContext(new DbContextOptionsBuilder<EchokrautDbContext>().UseSqlite(_connection).Options));
        _config.EchokrauTts.InstanceType = AlltalkInstanceType.Remote;

        _npcData.Setup(n => n.MappedNpcs).Returns(new List<NpcMapData>());
        _npcData.Setup(n => n.MappedPlayers).Returns(new List<NpcMapData>());
        _npcData.Setup(n => n.GetEchokrautVoices()).Returns(new List<EchokrautVoice>());
        _gameObjects.Setup(g => g.LocalPlayerName).Returns("Test Player");
        _backend.Setup(b => b.IsBackendReachableAsync()).ReturnsAsync(true);
        _audioFiles.Setup(a => a.GetLocalAudioPath(It.IsAny<string>(), It.IsAny<VoiceMessage>())).Returns("C:/audio/clip.wav");
        _audioFiles.Setup(a => a.WriteStreamToFile(It.IsAny<EKEventId>(), It.IsAny<VoiceMessage>(), It.IsAny<Stream>(), It.IsAny<string>(), false))
            .Returns<EKEventId, VoiceMessage, Stream, string, bool>((_, _, stream, _, _) =>
            {
                var copy = new MemoryStream();
                stream.Position = 0;
                stream.CopyTo(copy);
                _written.Add(copy.ToArray());
                return Task.FromResult(true);
            });

        _sut = new VoiceClipManagerService(_db, _backend.Object, _audioFiles.Object,
            new Mock<IAudioPlaybackService>().Object, _npcData.Object, _gameObjects.Object, log.Object, _config);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private VoiceClipEntity Clip(string speaker, string voiceKey, string text = "Hello there.")
    {
        var character = _db.UpsertCharacter(new CharacterEntity
        {
            Name = speaker, Race = (int)NpcRaces.Hyur, Gender = (int)Genders.Male, Language = 1,
        });
        var clip = _db.LogOrUpdateVoiceClip(new VoiceClipEntity
        {
            CharacterId = character.Id, NpcBaseId = 1, TextSource = 2, Language = 1,
            OriginalText = text, CleanedText = text, VoiceKey = voiceKey,
        });
        clip.Character = character;
        return clip;
    }

    private void BackendAnswers(params (VoiceClipGenerationResult Result, byte[]? Audio)[] answers)
    {
        var queue = new Queue<(VoiceClipGenerationResult, byte[]?)>(answers);
        _backend.Setup(b => b.GenerateBatchVoiceAsync(It.IsAny<VoiceMessage>(), It.IsAny<CancellationToken>()))
            .Returns<VoiceMessage, CancellationToken>((m, _) =>
            {
                var (result, audio) = queue.Dequeue();
                if (audio != null) m.Stream = new MemoryStream(audio);
                return Task.FromResult(result);
            });
    }

    [Fact]
    public async Task GenerateAllUnsaved_NoFittingVoice_CountedPerSpeaker_NothingSentToTheBackend()
    {
        var clips = new[] { Clip("Thancred", ""), Clip("Thancred", ""), Clip("", "") };

        var summary = await _sut.GenerateAllUnsaved(clips);

        Assert.Equal((3, 0, 0), (summary.NoVoice, summary.Generated, summary.Failed));
        Assert.Equal(new[] { "Thancred", "" }, summary.SpeakersWithoutVoice);
        Assert.Equal("0 generated · 3 without a voice (Thancred, Narrator)", VoiceClipGenerationText.Summary(summary));
        _backend.Verify(b => b.GenerateBatchVoiceAsync(It.IsAny<VoiceMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GenerateForVoiceClip_UnresolvedPlayerName_IsTheReason()
    {
        _gameObjects.Setup(g => g.LocalPlayerName).Returns("");
        var clip = Clip("Tataru", "Female_Lalafell.wav", $"Welcome back, {TalkTextHelper.PlaceholderFirstName}!");

        Assert.Equal(VoiceClipGenerationResult.UnresolvedPlayerName, await _sut.GenerateForVoiceClip(clip));
        Assert.Empty(_written);
    }

    [Fact]
    public async Task GenerateForVoiceClip_PreemptedByLiveLine_IsRetried_OnlyTheFullClipIsSaved()
    {
        var clip = Clip("Thancred", "Male_Hyur.wav");
        BackendAnswers((VoiceClipGenerationResult.Preempted, null), (VoiceClipGenerationResult.Generated, new byte[] { 1, 2, 3 }));

        var result = await _sut.GenerateForVoiceClip(clip);

        Assert.Equal(VoiceClipGenerationResult.Generated, result);
        Assert.Equal(new[] { new byte[] { 1, 2, 3 } }, _written);
        Assert.Equal("C:/audio/clip.wav", _db.GetVoiceClipGeneration(clip.Id, 0)?.SavePath);
    }

    [Fact]
    public async Task GenerateForVoiceClip_PreemptedEveryTime_GivesUpAsFailed_NothingSaved()
    {
        var clip = Clip("Thancred", "Male_Hyur.wav");
        BackendAnswers(Enumerable.Repeat((VoiceClipGenerationResult.Preempted, (byte[]?)null),
            VoiceClipManagerService.MaxPreemptRetries + 1).ToArray());

        Assert.Equal(VoiceClipGenerationResult.BackendFailed, await _sut.GenerateForVoiceClip(clip));
        Assert.Empty(_written);
        Assert.Null(_db.GetVoiceClipGeneration(clip.Id, 0));
    }

    [Fact]
    public async Task GenerateAllUnsaved_BackendUnreachable_SaysSo()
    {
        _backend.Setup(b => b.IsBackendReachableAsync()).ReturnsAsync(false);

        var summary = await _sut.GenerateAllUnsaved(new[] { Clip("Thancred", "Male_Hyur.wav") });

        Assert.True(summary.BackendUnreachable);
        Assert.Equal(0, summary.Generated);
    }

    [Fact]
    public async Task GenerateAllUnsaved_StopWhileWaitingForLive_EndsStopped_WithoutThrowing()
    {
        using var cts = new CancellationTokenSource();
        var waiting = new TaskCompletionSource();
        _backend.Setup(b => b.GenerateBatchVoiceAsync(It.IsAny<VoiceMessage>(), It.IsAny<CancellationToken>()))
            .Returns<VoiceMessage, CancellationToken>(async (_, ct) =>
            {
                waiting.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return VoiceClipGenerationResult.Generated;
            });

        var run = _sut.GenerateAllUnsaved(new[] { Clip("Thancred", "Male_Hyur.wav"), Clip("Minfilia", "Female_Hyur.wav") }, ct: cts.Token);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();
        var summary = await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(summary.Stopped);
        Assert.Equal((0, 0), (summary.Generated, summary.Failed));
        Assert.False(_sut.IsGenerating);
    }
}
