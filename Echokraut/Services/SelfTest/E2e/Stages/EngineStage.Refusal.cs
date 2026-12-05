using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echotools.Logging.Enums;

namespace Echokraut.Services.SelfTest.E2e.Stages;

/// <summary>
/// Part <c>refusal:omnivoice-no-transcript</c> (release test plan R2b), right after engine <c>omnivoice</c> and its option
/// part: a copy of a voice-pack sample without its transcript. (a) Wrapper default: it transcribes the sample (Whisper,
/// maybe downloaded now) and speaks. (b) ASR fallback off in the E2E install root's wrapper config: the wrapper refuses
/// with 422 and the plugin logs a Warning, no Error. The config is put back and the engine restarted on every path (a
/// stage restarted by a reload first); the copy and its transcript are in <see cref="E2eState.CreatedIds"/> before they
/// exist. Voice-pack audio only, nothing from the game.
/// </summary>
public sealed partial class EngineStage
{
    public const string NoTranscriptPart = "refusal:omnivoice-no-transcript";
    internal const string AsrConfigMark = "refusal-asr-config";
    internal const string NoTranscriptPrefix = "EkE2E_NoTranscript_";

    /// <summary>Part (a) may download and load Whisper (about 1.6 GB) before the first audio.</summary>
    internal static readonly TimeSpan TranscribeWait = TimeSpan.FromMinutes(20);
    internal static readonly TimeSpan RefusalWait = TimeSpan.FromMinutes(3);

    /// <summary>Both generations and two restarts (ASR off, put back), each at most one ready wait.</summary>
    internal TimeSpan NoTranscriptTimeout => TranscribeWait + RefusalWait + 2 * _readyWait + TimeSpan.FromMinutes(1);

    private static string WrapperConfig(string root) => Path.Combine(TtsPaths.EchokrauTtsRoot(root), "config.json");

    private async Task<(string Id, SelfTestOutcome Outcome)?> RunNoTranscriptAsync(E2eContext ctx, string id, CancellationToken ct)
    {
        if (id != OmniVoiceId || _generateWithVoice == null || _eventLog == null) return null;
        if (ctx.State.ResultOf(NoTranscriptPart) is { } done) return (NoTranscriptPart, done.Outcome);
        var (result, ms) = await SelfTestRunner.RunWithTimeoutAsync(c => NoTranscriptAsync(ctx, c), NoTranscriptTimeout, ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        ctx.ReportPart(new E2eStageReport(NoTranscriptPart, result.Outcome, result.Detail, ms));
        return (NoTranscriptPart, result.Outcome);
    }

    private async Task<SelfTestResult> NoTranscriptAsync(E2eContext ctx, CancellationToken ct)
    {
        var root = ctx.Request.InstallRoot;
        var samples = TtsPaths.EchokrauTtsSamples(root);
        if (E2eRefusalChecks.SourceSample(samples, NoTranscriptPrefix) is not { } source)
            return SelfTestResult.Skip($"No top-level voice-pack WAV with a transcript in {samples}.");

        var key = $"{NoTranscriptPrefix}{ctx.State.Id}.wav";
        var wav = Path.Combine(samples, key);
        var txt = E2eRefusalChecks.TranscriptOf(wav);
        ctx.State.CreatedIds.Add(CleanupStage.WavPrefix + wav);
        ctx.State.CreatedIds.Add(CleanupStage.WavPrefix + txt);
        ctx.Save();
        var notes = new List<string>();
        string? error = null;
        string? skipped = null;
        try
        {
            File.Delete(txt);
            File.Copy(source, wav, overwrite: true);

            var (bytes, genError, eventId) = await GenerateAsync(key, TranscribeWait, ct).ConfigureAwait(false);
            var written = File.Exists(txt) && new FileInfo(txt).Length > 0;
            error = E2eRefusalChecks.Judge(bytes, written, await EntriesAsync(eventId).ConfigureAwait(false), expectRefusal: false) is { } a
                ? $"ASR on: {a}{(genError != null ? $" ({genError})" : "")}" : null;
            if (error == null) notes.Add($"ASR on: {bytes} bytes, transcript written");

            var config = WrapperConfig(root);
            if (error == null && !File.Exists(config)) skipped = $"ASR off not checked: no wrapper config at {config}";
            else if (error == null)
            {
                var original = await File.ReadAllTextAsync(config, ct).ConfigureAwait(false);
                ctx.State.Marks[AsrConfigMark] = original;
                ctx.Save();
                await File.WriteAllTextAsync(config, E2eRefusalChecks.WithAsr(original, enabled: false), E2eRefusalChecks.ConfigEncoding, ct)
                    .ConfigureAwait(false);
                File.Delete(txt);
                if (await RestartAsync(ctx, "ASR off", ct).ConfigureAwait(false) is { } restart) error = "ASR off: " + restart;
                else
                {
                    (bytes, genError, eventId) = await GenerateAsync(key, RefusalWait, ct).ConfigureAwait(false);
                    error = E2eRefusalChecks.Judge(bytes, File.Exists(txt), await EntriesAsync(eventId).ConfigureAwait(false), expectRefusal: true) is { } b
                        ? $"ASR off: {b}{(genError != null ? $" ({genError})" : "")}" : null;
                    if (error == null) notes.Add("ASR off: 422 logged as Warning, no audio, no Error");
                }
            }
        }
        finally
        {
            if (await PutBackAsrConfigAsync(ctx, CancellationToken.None).ConfigureAwait(false) is { } back) notes.Add(back);
            foreach (var file in new[] { wav, txt })
            {
                try
                {
                    File.Delete(file);
                    ctx.State.CreatedIds.Remove(CleanupStage.WavPrefix + file);
                }
                catch (IOException ex) { notes.Add($"{Path.GetFileName(file)} left for cleanup: {ex.Message}"); }
                catch (UnauthorizedAccessException ex) { notes.Add($"{Path.GetFileName(file)} left for cleanup: {ex.Message}"); }
            }
            ctx.Save();
        }
        var detail = string.Join("; ", notes);
        // Without the 422 path the release test plan item must stay open: Skip, not Pass.
        if (error == null && skipped != null) return SelfTestResult.Skip($"{skipped}; {detail}.");
        return error == null ? SelfTestResult.Pass(detail + ".") : SelfTestResult.Fail(notes.Count == 0 ? error : $"{error} | {detail}");
    }

    /// <summary>The generation's own log entries; none when it never got an event id.</summary>
    private async Task<IReadOnlyList<Echotools.Logging.DataClasses.LogMessage>> EntriesAsync(int eventId) =>
        eventId == 0 ? [] : await _eventLog!(eventId).ConfigureAwait(false);

    private async Task<(long Bytes, string? Error, int EventId)> GenerateAsync(string key, TimeSpan wait, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(wait);
        try
        {
            var result = await _generateWithVoice!(key, E2eNoTranscriptText, cts.Token).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return result.Error == null && cts.IsCancellationRequested
                ? result with { Error = $"no answer within {wait.TotalMinutes:0} min" }
                : result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (0, $"no answer within {wait.TotalMinutes:0} min", 0);
        }
    }

    internal const string E2eNoTranscriptText = "This line checks a voice sample without transcript.";

    private async Task<string?> RestartAsync(E2eContext ctx, string label, CancellationToken ct)
    {
        await MeasuredAsync(ctx, $"restart {label}:{OmniVoiceId}", () =>
        {
            _engine.StopInstance(new EKEventId(0, TextSource.Backend));
            _engine.StartInstance();
        }).ConfigureAwait(false);
        return await _wait.WaitForReadyAsync(ctx, $"{OmniVoiceId} {label}", _readyWait, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the original wrapper config from the mark back (no BOM) and restarts a running or starting engine, which
    /// may run with the ASR fallback off. What was done, null when there was no mark.
    /// </summary>
    private async Task<string?> PutBackAsrConfigAsync(E2eContext ctx, CancellationToken ct)
    {
        if (!ctx.State.Marks.TryGetValue(AsrConfigMark, out var original)) return null;
        await File.WriteAllTextAsync(WrapperConfig(ctx.Request.InstallRoot), original, E2eRefusalChecks.ConfigEncoding, ct)
            .ConfigureAwait(false);
        ctx.State.Marks.Remove(AsrConfigMark);
        ctx.Save();
        if (!_engine.InstanceRunning && !_engine.InstanceStarting) return "wrapper config put back";
        var ready = await RestartAsync(ctx, "ASR put-back", ct).ConfigureAwait(false);
        return ready == null ? "wrapper config put back, restarted" : $"wrapper config put back, restart failed: {ready}";
    }

    /// <summary>A reload cut the part off with the ASR fallback off: config back, engine restarted, part reported skipped.</summary>
    private async Task RestoreInterruptedRefusalAsync(E2eContext ctx, CancellationToken ct)
    {
        if (await PutBackAsrConfigAsync(ctx, ct).ConfigureAwait(false) is not { } restored) return;
        if (ctx.State.ResultOf(NoTranscriptPart) == null)
            ctx.ReportPart(new E2eStageReport(NoTranscriptPart, SelfTestOutcome.Skipped, $"Interrupted by a reload; {restored}.", 0));
    }
}
