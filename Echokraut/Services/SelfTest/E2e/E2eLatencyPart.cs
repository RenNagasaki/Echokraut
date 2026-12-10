using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// Part <c>latency:&lt;engine&gt;</c> (plan 2026-12-07 T1): three <c>no_cache</c> generations on qwen-0.6b / qwen-1.7b;
/// the wrapper's own <c>first=</c> of each <c>tts request done</c> line is judged by its median. Run with the queue idle.
/// </summary>
public sealed class E2eLatencyPart
{
    /// <summary>Inclusive limit of the median with the game rendering next to Qwen (user decision 2026-12-07: the
    /// GPU is shared, measured ~0.9 s at 60 fps vs ~0.4 s with the game throttled).</summary>
    public const double MaxMedianSeconds = 1.0;

    public static readonly IReadOnlyList<string> Engines = ["qwen-0.6b", "qwen-1.7b"];

    private const int Generations = 3;

    private static readonly string[] Sentences =
    [
        "The old lighthouse keeper watched the quiet harbor",
        "A small red boat drifted toward the silver harbors",
        "Cold winds carried the scent of rain over the town",
    ];

    private readonly IE2eWrapperHttp _http;
    private readonly Func<string, IE2eWrapperLog> _logFor;
    private readonly TimeSpan _poll;
    private readonly TimeSpan _logWait;

    public E2eLatencyPart(IE2eWrapperHttp http, Func<string, IE2eWrapperLog> wrapperLog, TimeSpan? poll = null, TimeSpan? logWait = null)
    {
        _http = http;
        _logFor = wrapperLog;
        _poll = poll ?? TimeSpan.FromMilliseconds(250);
        _logWait = logWait ?? TimeSpan.FromSeconds(10);
    }

    public TimeSpan Timeout => TimeSpan.FromMinutes(5);

    public async Task<SelfTestResult> RunAsync(E2eContext ctx, string engine, string sample, CancellationToken ct)
    {
        if (!Engines.Contains(engine)) return SelfTestResult.Skip($"Latency is judged for {string.Join(" and ", Engines)}, not {engine}.");
        var log = _logFor(ctx.Request.InstallRoot);
        var suffix = RunWord(ctx.Request.Id);
        var firsts = new List<double>();
        for (var i = 0; i < Generations; i++)
        {
            var (seconds, failure) = await GenerateAsync(log, sample, $"{Sentences[i]} {suffix}.", ct).ConfigureAwait(false);
            if (seconds == null) return SelfTestResult.Fail($"generation {i + 1}: {failure}");
            firsts.Add(seconds.Value);
        }

        var median = firsts.OrderBy(f => f).ElementAt(Generations / 2);
        var detail = $"wrapper first {string.Join(" / ", firsts.Select(Format))} s, median {Format(median)} s";
        return median <= MaxMedianSeconds
            ? SelfTestResult.Pass(detail)
            : SelfTestResult.Fail($"{detail} is above {Format(MaxMedianSeconds)} s");
    }

    private async Task<(double? Seconds, string? Failure)> GenerateAsync(IE2eWrapperLog log, string sample, string text, CancellationToken ct)
    {
        var mark = log.Mark();
        using (var call = await _http.StartTtsAsync(sample, text, true, ct).ConfigureAwait(false))
        {
            if (call == null) return (null, "the wrapper refused POST /tts");
            await call.ReadToEndAsync(ct).ConfigureAwait(false);
        }

        var attempts = Math.Max(1, (int)Math.Ceiling(_logWait / _poll));
        IReadOnlyList<string> lines = [];
        for (var i = 0; i < attempts; i++)
        {
            lines = log.Since(mark);
            if (E2eInstallerLog.TtsStarts(lines) >= 1 && lines.Any(IsDone)) break;
            await Task.Delay(_poll, ct).ConfigureAwait(false);
        }

        var starts = E2eInstallerLog.TtsStarts(lines);
        if (starts > 1) return (null, $"{starts} tts request start lines since the mark, expected exactly one");
        if (starts == 0 || !lines.Any(IsDone))
            return (null, $"no tts request {(starts == 0 ? "start" : "done")} line within {Format(_logWait.TotalSeconds)} s");
        return E2eInstallerLog.FirstAudioSeconds(lines);
    }

    private static bool IsDone(string line) => line.Contains("tts request done: job=", StringComparison.Ordinal);

    private static string Format(double seconds) => seconds.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>The run id as letters (digits become a-j), so the text carries no digit but is unique per run.</summary>
    private static string RunWord(string id) =>
        new(id.Select(c => c is >= '0' and <= '9' ? (char)('a' + (c - '0')) : char.IsLetter(c) ? char.ToLowerInvariant(c) : 'x').ToArray());
}
