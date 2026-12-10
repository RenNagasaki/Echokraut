using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.Services.SelfTest;
using Echokraut.Services.SelfTest.E2e;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

public class E2eLatencyPartTests
{
    private readonly FakeLatencyWrapper _wrapper = new();

    private static E2eLatencyPart PartFor(FakeLatencyWrapper w) =>
        new(w, _ => w.Log, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(20));

    private static E2eContext Ctx(string id = "r1") => new(E2eStateStoreTests.State(id), () => { }, _ => { });

    private Task<SelfTestResult> Run(string engine = "qwen-0.6b") =>
        PartFor(_wrapper).RunAsync(Ctx(), engine, "Narrator.wav", CancellationToken.None);

    [Fact]
    public async Task ThreeFastGenerations_Pass_WithMedianDetail()
    {
        _wrapper.Firsts = ["0.31", "0.29", "0.35"];
        var r = await Run();
        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal("wrapper first 0.31 / 0.29 / 0.35 s, median 0.31 s", r.Detail);
    }

    [Fact]
    public async Task MedianExactlyAtTheLimit_Passes()
    {
        _wrapper.Firsts = ["1.00", "0.10", "1.20"];
        Assert.Equal(SelfTestOutcome.Pass, (await Run("qwen-1.7b")).Outcome);
    }

    [Fact]
    public async Task MeasuredWithTheGameRunning_Passes()
    {
        _wrapper.Firsts = ["0.98", "0.88", "0.89"];
        Assert.Equal(SelfTestOutcome.Pass, (await Run("qwen-0.6b")).Outcome);
    }

    [Fact]
    public async Task MedianAboveTheLimit_Fails()
    {
        _wrapper.Firsts = ["1.01", "0.10", "1.20"];
        var r = await Run();
        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("wrapper first 1.01 / 0.10 / 1.20 s, median 1.01 s is above 1.00 s", r.Detail);
    }

    [Fact]
    public async Task OneSlowRunAmongFast_MedianStillPasses()
    {
        _wrapper.Firsts = ["2.00", "0.20", "0.30"];
        var r = await Run();
        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal("wrapper first 2.00 / 0.20 / 0.30 s, median 0.30 s", r.Detail);
    }

    [Theory]
    [InlineData("qwen-1.7b", SelfTestOutcome.Pass, 3)]
    [InlineData("pocket", SelfTestOutcome.Skipped, 0)]
    [InlineData("xtts", SelfTestOutcome.Skipped, 0)]
    public async Task OnlyQwenEnginesAreJudged(string engine, SelfTestOutcome expected, int requests)
    {
        var r = await Run(engine);
        Assert.Equal(expected, r.Outcome);
        Assert.Equal(requests, _wrapper.Texts.Count);
    }

    [Fact]
    public async Task FirstNotAvailable_Fails_WithReason()
    {
        _wrapper.Firsts = ["0.30", "n/a", "0.30"];
        var r = await Run();
        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("generation 2: the wrapper logged first=n/a (no first audio measured)", r.Detail);
    }

    [Fact]
    public async Task DoneLineMissing_Fails_AfterTheWait()
    {
        _wrapper.DropDoneOf = 0;
        var r = await Run();
        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("generation 1: no tts request done line within 0.02 s", r.Detail);
    }

    [Fact]
    public async Task TwoDoneLinesForOneRequest_Fail()
    {
        _wrapper.ExtraDoneOf = 0;
        var r = await Run();
        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("generation 1: 2 tts request done lines since the mark, expected exactly one", r.Detail);
    }

    [Fact]
    public async Task RefusedRequest_Fails()
    {
        _wrapper.Refuse = true;
        var r = await Run();
        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("generation 1: the wrapper refused POST /tts", r.Detail);
    }

    [Fact]
    public async Task Requests_AreNoCache_Distinct_EquallyLong_WithoutDigits_AndUniquePerRun()
    {
        await Run();
        Assert.Equal(3, _wrapper.Texts.Count);
        Assert.Equal(3, _wrapper.Texts.Distinct().Count());
        Assert.Single(_wrapper.Texts.Select(t => t.Length).Distinct());
        Assert.All(_wrapper.Texts, t => Assert.DoesNotContain(t, char.IsDigit));
        Assert.All(_wrapper.NoCache, Assert.True);
        Assert.All(_wrapper.Samples, s => Assert.Equal("Narrator.wav", s));

        var other = new FakeLatencyWrapper();
        await PartFor(other).RunAsync(Ctx("other-run-77"), "qwen-0.6b", "Narrator.wav", CancellationToken.None);
        Assert.Empty(_wrapper.Texts.Intersect(other.Texts));
    }

    [Fact]
    public async Task EachGenerationIsMarked_SoOnlyItsOwnLinesCount()
    {
        _wrapper.Firsts = ["0.10", "0.20", "0.30"];
        var r = await Run();
        Assert.Equal("wrapper first 0.10 / 0.20 / 0.30 s, median 0.20 s", r.Detail);
    }

    [Fact]
    public void Timeout_CoversThreeGenerations() =>
        Assert.Equal(TimeSpan.FromMinutes(5), PartFor(_wrapper).Timeout);

    private sealed class FakeLatencyWrapper : IE2eWrapperHttp
    {
        public readonly FakeLog Log = new();
        public IReadOnlyList<string> Firsts = ["0.30", "0.30", "0.30"];
        public int DropDoneOf = -1, ExtraDoneOf = -1;
        public bool Refuse;
        public readonly List<string> Texts = [], Samples = [];
        public readonly List<bool> NoCache = [];

        public Task<IE2eTtsCall?> StartTtsAsync(string sample, string text, bool noCache, CancellationToken ct)
        {
            if (Refuse) return Task.FromResult<IE2eTtsCall?>(null);
            var n = Texts.Count;
            Texts.Add(text);
            Samples.Add(sample);
            NoCache.Add(noCache);
            var job = $"job-{n}";
            Log.Add($"[t] {{\"event\":\"log\",\"message\":\"tts request start: job={job} sample={sample} chars={text.Length}\"}}");
            var first = Firsts[n] == "n/a" ? "n/a" : Firsts[n] + "s";
            if (n != DropDoneOf)
                Log.Add($"[t] {{\"event\":\"log\",\"message\":\"tts request done: job={job} generated=1.00s audio=2.00s rtf=0.50 first={first} parts=1\"}}");
            if (n == ExtraDoneOf)
                Log.Add($"[t] {{\"event\":\"log\",\"message\":\"tts request done: job=extra generated=1.00s audio=2.00s rtf=0.50 first=0.20s parts=1\"}}");
            return Task.FromResult<IE2eTtsCall?>(new Call(job));
        }

        public Task<E2eWrapperHealth?> HealthAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> CancelAsync(string jobId, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> JobStateAsync(string jobId, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> PageAsync(CancellationToken ct) => throw new NotSupportedException();

        private sealed class Call(string jobId) : IE2eTtsCall
        {
            public string Cache => "bypass";
            public string JobId => jobId;
            public long BytesRead => 1;
            public long? FirstByteMs => 1;
            public Task<string> ReadToEndAsync(CancellationToken ct) => Task.FromResult("00");
            public void Dispose() { }
        }

        internal sealed class FakeLog : IE2eWrapperLog
        {
            private readonly List<string> _lines = [];
            public void Add(string l) => _lines.Add(l);
            public long Mark() => _lines.Count;
            public IReadOnlyList<string> Since(long mark) => _lines.Skip((int)mark).ToList();
        }
    }
}
