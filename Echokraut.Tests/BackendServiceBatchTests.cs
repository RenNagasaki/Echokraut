using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Dalamud.Game;
using Dalamud.Game.ClientState.Objects.Enums;
using Echokraut.Backend;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Services;
using Echokraut.Services.Queue;
using Echokraut.Tests.SelfTest;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace Echokraut.Tests;

/// <summary>
/// <see cref="BackendService.GenerateBatchVoiceAsync"/>: Voice Clip Manager generation gives way to
/// live dialogue — it waits for an idle live queue, and on EchokrauTTS a live line cancels the batch
/// request by its own job id. The TTS client (HTTP) is the mocked boundary.
/// </summary>
public sealed class BackendServiceBatchTests : IDisposable
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
    private readonly Mock<IVoiceMessageQueue> _queue = new();
    private readonly Mock<ITTSBackend> _tts = new();
    private readonly Configuration _config = new();
    private QueueStatistics _stats = new();
    private VoiceMessageEntry? _liveEntry;
    private BackendService? _svc;

    public BackendServiceBatchTests()
    {
        _queue.Setup(q => q.GetStatistics()).Returns(() => _stats);
        _queue.Setup(q => q.TryDequeuePendingGeneration(out It.Ref<VoiceMessageEntry?>.IsAny))
            .Returns(new TryDequeue((out VoiceMessageEntry? e) =>
            {
                e = Interlocked.Exchange(ref _liveEntry, null);
                return e != null;
            }));
    }

    private delegate bool TryDequeue(out VoiceMessageEntry? entry);

    public void Dispose() => _svc?.Dispose();

    private BackendService Build(TTSBackends engine = TTSBackends.EchokrauTTS)
    {
        _config.BackendSelection = engine;
        // Local with a stopped instance: generation is on, but the ctor's RefreshBackend cannot
        // connect and so never replaces the mocked client.
        _config.EchokrauTts.InstanceType = AlltalkInstanceType.Local;
        _config.Alltalk.InstanceType = AlltalkInstanceType.Local;
        _svc = new BackendService(
            _queue.Object,
            SelfTestFixtures.Log().Object,
            _config,
            new Mock<IAlltalkInstanceService>().Object,
            new Mock<IEchokrauTtsInstanceService>().Object,
            new Mock<INpcDataService>().Object,
            new Mock<IAudioFileService>().Object,
            new Mock<IDatabaseService>().Object,
            new Mock<IAudioPlaybackService>().Object,
            new Mock<IGameVoiceReferenceService>().Object,
            _time)
        {
            BackendForTests = _tts.Object,
            LiveIdlePoll = TimeSpan.FromSeconds(1),
            LiveIdleGrace = TimeSpan.FromSeconds(2),
        };
        return _svc;
    }

    private static VoiceMessage Message(string text) => new()
    {
        Text = text,
        Speaker = new NpcMapData(ObjectKind.EventNpc) { Name = "Thancred", voice = "Male_Hyur.wav" },
        Language = ClientLanguage.English,
        EventId = new EKEventId(1, TextSource.AddonTalk),
    };

    /// <summary>The TTS answer for one message: optional job id, then the PCM once <paramref name="release"/> completes.</summary>
    private TaskCompletionSource SetupTts(VoiceMessage message, byte[] pcm, string? jobId = null, Task? release = null, Task? beforeJobId = null)
    {
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tts.Setup(t => t.GenerateAudioStreamFromVoice(It.IsAny<EKEventId>(), It.Is<VoiceMessage>(m => ReferenceEquals(m, message)),
                It.IsAny<string>(), It.IsAny<ClientLanguage>(), It.IsAny<Action<string>?>(), It.IsAny<InlineVoiceReference?>()))
            .Returns<EKEventId, VoiceMessage, string, ClientLanguage, Action<string>?, InlineVoiceReference?>(async (_, _, _, _, onJob, _) =>
            {
                called.TrySetResult();
                if (beforeJobId != null) await beforeJobId;
                if (jobId != null) onJob?.Invoke(jobId);
                if (release != null) await release;
                return new MemoryStream(pcm);
            });
        return called;
    }

    private TaskCompletionSource<string> CaptureStop()
    {
        var stopped = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _tts.Setup(t => t.StopGenerating(It.IsAny<EKEventId>(), It.IsAny<string?>()))
            .Returns<EKEventId, string?>((_, id) => { stopped.TrySetResult(id ?? ""); return Task.CompletedTask; });
        return stopped;
    }

    private static byte[] ReadAll(Stream s)
    {
        var copy = new MemoryStream();
        s.Position = 0;
        s.CopyTo(copy);
        return copy.ToArray();
    }

    [Fact]
    public async Task LiveIdle_GeneratesAtOnce_WithTheWholeClipInMemory()
    {
        var svc = Build();
        var message = Message("batch");
        SetupTts(message, new byte[] { 1, 2, 3, 4 });

        var result = await svc.GenerateBatchVoiceAsync(message).WaitAsync(Deadline);

        Assert.Equal(VoiceClipGenerationResult.Generated, result);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, ReadAll(message.Stream));
    }

    [Fact]
    public async Task LiveLineActive_WaitsUntilTheQueueStaysIdleForTheGrace()
    {
        var svc = Build();
        var polls = Channel.CreateUnbounded<TaskCompletionSource>();
        svc.PollDelayForTests = (_, ct) =>
        {
            var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => tick.TrySetCanceled());
            polls.Writer.TryWrite(tick);
            return tick.Task;
        };
        var message = Message("batch");
        var called = SetupTts(message, new byte[] { 9 });
        _stats = new QueueStatistics { Playing = 1 };

        var run = svc.GenerateBatchVoiceAsync(message);
        Assert.True(svc.BatchWaitingForLive);

        // Each tick: wait for the poll to be parked, move the clock one poll on, release it, and
        // wait until the waiter decided (parked again or done).
        async Task Tick()
        {
            var tick = await polls.Reader.ReadAsync().AsTask().WaitAsync(Deadline);
            _time.Advance(svc.LiveIdlePoll);
            tick.SetResult();
            await Task.WhenAny(polls.Reader.WaitToReadAsync().AsTask(), run).WaitAsync(Deadline);
        }

        await Tick();
        await Tick();
        Assert.False(called.Task.IsCompleted);

        _stats = new QueueStatistics();
        await Tick(); // first idle poll: grace starts
        await Tick(); // 1 s idle
        Assert.False(run.IsCompleted);
        await Tick(); // 2 s idle = grace

        Assert.Equal(VoiceClipGenerationResult.Generated, await run.WaitAsync(Deadline));
        Assert.False(svc.BatchWaitingForLive);
    }

    [Fact]
    public async Task StopWhileWaitingForLive_Throws_NothingSent()
    {
        var svc = Build();
        var message = Message("batch");
        var called = SetupTts(message, new byte[] { 9 });
        _stats = new QueueStatistics { PendingGeneration = 1 };
        using var cts = new CancellationTokenSource();

        var run = svc.GenerateBatchVoiceAsync(message, cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Deadline));
        Assert.False(called.Task.IsCompleted);
        Assert.False(svc.BatchWaitingForLive);
    }

    [Fact]
    public async Task EchokrauTts_LiveLineDuringBatch_CancelsTheBatchJob_AndDropsItsAudio()
    {
        var svc = Build();
        var stopped = CaptureStop();
        var release = new TaskCompletionSource();
        var batch = Message("batch");
        var batchCalled = SetupTts(batch, new byte[] { 1, 2 }, jobId: "batch-job", release: release.Task);
        var live = Message("live");
        var liveCalled = SetupTts(live, new byte[] { 7 });

        var run = svc.GenerateBatchVoiceAsync(batch);
        await batchCalled.Task.WaitAsync(Deadline);
        _liveEntry = new VoiceMessageEntry(live);

        Assert.Equal("batch-job", await stopped.Task.WaitAsync(Deadline));
        await liveCalled.Task.WaitAsync(Deadline);
        release.SetResult();

        Assert.Equal(VoiceClipGenerationResult.Preempted, await run.WaitAsync(Deadline));
        Assert.Null(batch.Stream);
    }

    [Fact]
    public async Task EchokrauTts_LiveLineBeforeTheBatchJobIdArrived_CancelsOnceTheIdComes()
    {
        var svc = Build();
        var stopped = CaptureStop();
        var idArrives = new TaskCompletionSource();
        var batch = Message("batch");
        var batchCalled = SetupTts(batch, new byte[] { 1, 2 }, jobId: "late-job", beforeJobId: idArrives.Task);
        var live = Message("live");
        var liveCalled = SetupTts(live, new byte[] { 7 });

        var run = svc.GenerateBatchVoiceAsync(batch);
        await batchCalled.Task.WaitAsync(Deadline);
        _liveEntry = new VoiceMessageEntry(live);
        await liveCalled.Task.WaitAsync(Deadline);
        Assert.False(stopped.Task.IsCompleted);
        idArrives.SetResult();

        Assert.Equal("late-job", await stopped.Task.WaitAsync(Deadline));
        Assert.Equal(VoiceClipGenerationResult.Preempted, await run.WaitAsync(Deadline));
    }

    [Fact]
    public async Task AllTalk_LiveLineDuringBatch_DoesNotPreempt_TheBatchClipIsKept()
    {
        var svc = Build(TTSBackends.Alltalk);
        var release = new TaskCompletionSource();
        var batch = Message("batch");
        var batchCalled = SetupTts(batch, new byte[] { 1, 2 }, release: release.Task);
        var live = Message("live");
        var liveCalled = SetupTts(live, new byte[] { 7 });

        var run = svc.GenerateBatchVoiceAsync(batch);
        await batchCalled.Task.WaitAsync(Deadline);
        _liveEntry = new VoiceMessageEntry(live);
        await liveCalled.Task.WaitAsync(Deadline);
        release.SetResult();

        Assert.Equal(VoiceClipGenerationResult.Generated, await run.WaitAsync(Deadline));
        Assert.Equal(new byte[] { 1, 2 }, ReadAll(batch.Stream));
    }

    [Fact]
    public async Task LiveGenerationOff_IsDisabled_NothingSent()
    {
        var svc = Build();
        _config.EchokrauTts.InstanceType = AlltalkInstanceType.None;
        var message = Message("batch");
        var called = SetupTts(message, new byte[] { 1 });

        Assert.Equal(VoiceClipGenerationResult.Disabled, await svc.GenerateBatchVoiceAsync(message));
        Assert.False(called.Task.IsCompleted);
    }
}
