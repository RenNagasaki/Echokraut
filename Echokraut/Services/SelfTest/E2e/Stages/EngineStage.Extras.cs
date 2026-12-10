using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Echokraut.Services.SelfTest.E2e.Stages;

/// <summary>
/// Parts that measure a passed engine for the release test plan (plan 2026-12-07): Pocket fr/ja fallback through
/// the plugin, wrapper <c>first</c> latency for Qwen, FPS on the same dialog per engine, and the FPS comparison
/// after the loop. Each runs once per run (a done part is not repeated after a reload).
/// </summary>
public sealed partial class EngineStage
{
    /// <summary>The measuring parts for an engine that just passed, in order: pocket language, latency, fps.</summary>
    private async Task<List<(string Id, SelfTestOutcome Outcome)>> RunExtrasAsync(E2eContext ctx, string id, CancellationToken ct)
    {
        var outcomes = new List<(string Id, SelfTestOutcome Outcome)>();
        if (_pocketLanguage != null && id == "pocket")
            outcomes.Add(await RunPartAsync(ctx, E2ePocketLanguagePart.PartId, _pocketLanguage.Timeout,
                c => _pocketLanguage.RunAsync(ctx, c), ct).ConfigureAwait(false));
        if (_latency != null && E2eLatencyPart.Engines.Contains(id))
            outcomes.Add(await RunPartAsync(ctx, LatencyPartId(id), _latency.Timeout,
                c => LatencyAsync(ctx, id, c), ct).ConfigureAwait(false));
        if (_fps != null && E2eFpsPart.Engines.Contains(id))
            outcomes.Add(await RunPartAsync(ctx, E2eFpsPart.PartId(id), _fps.Timeout,
                c => _fps.RunAsync(ctx, id, c), ct).ConfigureAwait(false));
        return outcomes;
    }

    public static string LatencyPartId(string engineId) => "latency:" + engineId;

    private Task<SelfTestResult> LatencyAsync(E2eContext ctx, string id, CancellationToken ct) =>
        _testVoice?.Invoke() is { } sample
            ? _latency!.RunAsync(ctx, id, sample, ct)
            : Task.FromResult(SelfTestResult.Skip("No enabled voice to generate with."));

    /// <summary><c>fps:compare</c> after the loop, when the run asked for at least one FPS engine.</summary>
    private (string Id, SelfTestOutcome Outcome)? CompareFps(E2eContext ctx)
    {
        if (_fps == null || !ctx.Request.Engines.Any(e => E2eFpsPart.Engines.Contains(e.Trim().ToLowerInvariant()))) return null;
        if (ctx.State.ResultOf(E2eFpsPart.CompareId) is { } done) return (E2eFpsPart.CompareId, done.Outcome);
        var result = E2eFpsPart.Compare(ctx.State.Telemetry);
        ctx.ReportPart(new E2eStageReport(E2eFpsPart.CompareId, result.Outcome, result.Detail, 0));
        return (E2eFpsPart.CompareId, result.Outcome);
    }

    private static async Task<(string Id, SelfTestOutcome Outcome)> RunPartAsync(E2eContext ctx, string part, TimeSpan timeout,
        Func<CancellationToken, Task<SelfTestResult>> run, CancellationToken ct)
    {
        if (ctx.State.ResultOf(part) is { } done) return (part, done.Outcome);
        var (result, ms) = await SelfTestRunner.RunWithTimeoutAsync(run, timeout, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        ctx.ReportPart(new E2eStageReport(part, result.Outcome, result.Detail, ms));
        return (part, result.Outcome);
    }

    /// <summary>Budget of the measuring parts over the whole loop.</summary>
    private TimeSpan ExtrasTimeout =>
        (_pocketLanguage?.Timeout ?? TimeSpan.Zero)
        + (_latency?.Timeout ?? TimeSpan.Zero) * E2eLatencyPart.Engines.Count
        + (_fps?.Timeout ?? TimeSpan.Zero) * E2eFpsPart.Engines.Length;
}
