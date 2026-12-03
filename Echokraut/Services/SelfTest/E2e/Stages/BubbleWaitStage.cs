using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Services.Queue;
using Echokraut.Services.SelfTest.Checks;
using Echokraut.Services.SelfTest.E2e.Scenarios;

namespace Echokraut.Services.SelfTest.E2e.Stages;

/// <summary>
/// Opt-in stage <c>bubble-wait</c> (plan docs/plans/ingame-e2e.md › C4, <c>start.sh --bubble-wait MIN</c>): the user stands
/// the character where NPCs talk in speech bubbles before the run; the stage only waits (never moves, never clicks) up
/// to <see cref="E2eRequest.BubbleWaitMinutes"/> for a bubble line. Unlike the <c>scenarios:bubble</c> sub-scenario no
/// bubble is a fail here (the spot was chosen for it); a played line must name its speaker.
/// </summary>
public sealed class BubbleWaitStage(Configuration config, IVoiceMessageQueue queue, TimeProvider? time = null) : E2eStage
{
    public const string StageId = "bubble-wait";
    internal const int DefaultMinutes = 5;

    public override string Id => StageId;
    public override bool ExplicitOnly => true;
    public override IReadOnlyList<string> Needs => [FirstTimeStage.StageId];
    public override TimeSpan Timeout => TimeSpan.FromMinutes(E2eRequest.MaxBubbleWaitMinutes + 3);

    public override async Task<SelfTestResult> RunAsync(E2eContext ctx, CancellationToken ct)
    {
        if (!ctx.State.ConfigIsE2e) return SelfTestResult.Skip("Only on an E2E config (after reset), never on the real one.");
        if (LiveGeneration.SkipIfNone(config) is { } skip) return skip;
        var wait = TimeSpan.FromMinutes(ctx.Request.BubbleWaitMinutes ?? DefaultMinutes);
        var (entry, result) = await BubbleScenario.WaitAsync(ctx, config, queue, wait, time ?? TimeProvider.System, ct).ConfigureAwait(false);
        if (result.Outcome != SelfTestOutcome.Pass || entry == null) return result;
        return Judge(entry.Message.Speaker?.Name) is { } problem
            ? SelfTestResult.Fail($"{problem} | {result.Detail}")
            : result;
    }

    /// <summary>A bubble line must name its speaker (an unnamed one picks a random voice, plan › BackendService gotchas).</summary>
    internal static string? Judge(string? speaker) =>
        string.IsNullOrWhiteSpace(speaker) || speaker.Trim() == "???" ? $"the bubble line has no speaker name ('{speaker}')" : null;
}
