using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Services.SelfTest;
using Echokraut.Services.SelfTest.E2e;
using Moq;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

public class E2eFpsPartTests
{
    private long _now;
    private readonly E2eFrameMonitor _frames;
    private readonly E2eState _state = E2eStateStoreTests.State();
    private readonly WrapperHttpStageTests.FakeLog _log = new();
    private readonly List<string> _spoken = new();
    private readonly List<(int Count, double Ms)> _idle = new() { (100, 8) };
    private readonly List<(int Count, double Ms)> _perSentence = new() { (24, 10), (1, 40) };
    private int _startsPerSentence = 1;
    private int _sentencesLogged = 4;
    private string? _speakError;
    private bool _speakWasCalled;

    public E2eFpsPartTests() => _frames = new E2eFrameMonitor(() => _now, 1000);

    private void Feed(int count, double ms)
    {
        for (var i = 0; i < count; i++)
        {
            _now += (long)ms;
            _frames.OnFrame();
        }
    }

    private E2eFpsPart Part()
    {
        var gpu = new Mock<IE2eGpuProbe>();
        gpu.Setup(g => g.SampleAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new E2eGpuSample(4000, 12000, 63));
        var probes = new E2eTelemetryProbes(_frames, gpu.Object, _ => Task.FromResult<EchokrauTtsHealthResponse?>(null),
            () => 0, Mock.Of<IE2eInstallFootprint>(), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1));
        return new E2eFpsPart(probes, _ => _log, Speak, IdleWait, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(2), () => _backgroundLimit);
    }

    private bool? _backgroundLimit = false;
    private bool _idleWaited;

    private Task IdleWait(TimeSpan window, CancellationToken ct)
    {
        _idleWaited = true;
        foreach (var (count, ms) in _idle) Feed(count, ms);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Run_BackgroundFpsLimitOn_SkipsBeforeMeasuring()
    {
        _backgroundLimit = true;
        Feed(1, 8);

        var r = await Part().RunAsync(Ctx(), "xtts", CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Contains("'limit FPS in the background' is on", r.Detail);
        Assert.False(_idleWaited);
        Assert.False(_speakWasCalled);
        Assert.Empty(_state.Telemetry.Fps);
    }

    [Fact]
    public async Task Run_BackgroundFpsLimitUnknown_StillMeasures()
    {
        _backgroundLimit = null;
        Feed(1, 8);

        var r = await Part().RunAsync(Ctx(), "xtts", CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.True(_idleWaited);
    }

    private Task<string?> Speak(E2eContext ctx, string text, CancellationToken ct)
    {
        _speakWasCalled = true;
        _spoken.Add(text);
        if (_speakError != null) return Task.FromResult<string?>(_speakError);
        foreach (var (count, ms) in _perSentence) Feed(count, ms);
        if (_spoken.Count <= _sentencesLogged)
            for (var i = 0; i < _startsPerSentence; i++) _log.Add($"tts request start: job=j{_spoken.Count}-{i} text=x");
        return Task.FromResult<string?>(null);
    }

    private E2eContext Ctx() => new(_state, () => { }, _ => { });

    [Fact]
    public async Task Run_Passes_StoresTelemetry_AndReportsNumbers()
    {
        Feed(1, 8);

        var r = await Part().RunAsync(Ctx(), "xtts", CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal("idle 125 fps; dialog mean 89 / min 25 / 1% low 25 fps; GPU 63 % avg", r.Detail);
        var stored = Assert.Single(_state.Telemetry.Fps);
        Assert.Equal("xtts", stored.Engine);
        Assert.Equal(100, stored.Idle!.Frames);
        Assert.Equal(100, stored.Dialog!.Frames);
        Assert.Equal(63, stored.Gpu!.GpuUtilMax);
    }

    [Fact]
    public async Task Run_SendsFourDistinctSentences_EachUniquePerEngineAndRun()
    {
        Feed(1, 8);
        await Part().RunAsync(Ctx(), "xtts", CancellationToken.None);
        var xtts = _spoken.ToList();
        _spoken.Clear();
        await Part().RunAsync(Ctx(), "qwen-0.6b", CancellationToken.None);

        Assert.Equal(4, xtts.Count);
        Assert.Equal(4, xtts.Distinct().Count());
        for (var i = 0; i < 4; i++)
        {
            Assert.StartsWith(E2eFpsPart.Dialog[i], xtts[i]);
            Assert.NotEqual(xtts[i], _spoken[i]);
        }
        Assert.NotEqual(E2eFpsPart.UniqueWord("r1", "xtts"), E2eFpsPart.UniqueWord("r2", "xtts"));
        Assert.Equal(E2eFpsPart.UniqueWord("r1", "xtts"), E2eFpsPart.UniqueWord("r1", "xtts"));
    }

    [Fact]
    public async Task Run_RerunReplacesTheEnginesEntry()
    {
        Feed(1, 8);
        var part = Part();
        await part.RunAsync(Ctx(), "xtts", CancellationToken.None);
        await part.RunAsync(Ctx(), "xtts", CancellationToken.None);

        Assert.Single(_state.Telemetry.Fps);
    }

    [Fact]
    public async Task Run_IdleAtTwentyFps_IsThrottled_AndSkipsWithoutSpeaking()
    {
        _idle.Clear();
        _idle.Add((50, 50));
        Feed(1, 8);

        var r = await Part().RunAsync(Ctx(), "xtts", CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Contains("throttled", r.Detail);
        Assert.Contains("20 fps", r.Detail);
        Assert.False(_speakWasCalled);
        Assert.Empty(_state.Telemetry.Fps);
    }

    [Fact]
    public async Task Run_IdleJustAboveTwentyFps_Runs()
    {
        _idle.Clear();
        _idle.Add((50, 47));
        Feed(1, 8);

        var r = await Part().RunAsync(Ctx(), "xtts", CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.True(_speakWasCalled);
    }

    [Fact]
    public async Task Run_FrameAboveFreezeLimit_Fails()
    {
        _perSentence.Add((1, 1500));
        Feed(1, 8);

        var r = await Part().RunAsync(Ctx(), "xtts", CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("froze", r.Detail);
        Assert.Contains("1500 ms", r.Detail);
    }

    [Fact]
    public async Task Run_FewerThanFourGenerationStarts_Fails()
    {
        _sentencesLogged = 3;
        Feed(1, 8);

        var r = await Part().RunAsync(Ctx(), "xtts", CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("3 of 4", r.Detail);
    }

    [Fact]
    public async Task Run_MoreThanFourGenerationStarts_Fails()
    {
        _startsPerSentence = 2;
        Feed(1, 8);

        var r = await Part().RunAsync(Ctx(), "xtts", CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("8 of 4", r.Detail);
    }

    [Fact]
    public async Task Run_SpeakError_FailsWithThatError()
    {
        _speakError = "The line was not queued: stopped by a rule";
        Feed(1, 8);

        var r = await Part().RunAsync(Ctx(), "xtts", CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("The line was not queued: stopped by a rule", r.Detail);
    }

    [Fact]
    public async Task Run_NoDialogFrames_Fails()
    {
        _perSentence.Clear();
        Feed(1, 8);

        var r = await Part().RunAsync(Ctx(), "xtts", CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("no frames", r.Detail);
    }

    [Fact]
    public async Task Run_NoIdleFrames_FailsWithoutSpeaking()
    {
        _idle.Clear();

        var r = await Part().RunAsync(Ctx(), "xtts", CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("no frames", r.Detail);
        Assert.False(_speakWasCalled);
    }

    private static E2eFpsTelemetry Entry(string engine, double idleMs, double dialogMs) => new()
    {
        Engine = engine,
        Idle = E2eFrameMonitor.Summarize(new[] { idleMs }),
        Dialog = E2eFrameMonitor.Summarize(new[] { dialogMs, dialogMs * 2 }),
        Gpu = new E2eGpuStats(1, 1, 1, 50, 50),
    };

    [Fact]
    public void Compare_WithTwoOrMoreEngines_OneLineEachInCatalogOrder()
    {
        var t = new E2eTelemetry();
        t.Fps.Add(Entry("qwen-1.7b", 10, 20));
        t.Fps.Add(Entry("xtts", 8, 10));
        t.Fps.Add(Entry("other", 5, 5));

        var r = E2eFpsPart.Compare(t);

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal(
            "xtts: idle 125 fps; dialog mean 67 / min 50 / 1% low 50 fps; GPU 50 % avg | " +
            "qwen-1.7b: idle 100 fps; dialog mean 33 / min 25 / 1% low 25 fps; GPU 50 % avg",
            r.Detail);
    }

    [Fact]
    public void Compare_WithOneEngine_Skips()
    {
        var t = new E2eTelemetry();
        t.Fps.Add(Entry("xtts", 8, 10));
        t.Fps.Add(Entry("other", 5, 5));

        var r = E2eFpsPart.Compare(t);

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Contains("1 of 3", r.Detail);
    }
}
