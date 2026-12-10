using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Services.SelfTest.Checks;
using Echokraut.Services.SelfTest.E2e.Stages;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// Part <c>options:pocket-language</c>: Pocket's language fallback through the plugin, with the client
/// language replaced in memory (<see cref="IEchokrauTtsInstanceService.SetClientLanguageOverride"/>).
/// <c>fr</c> on 6 layers: the installer's Mode line carries <c>language=fr</c>, the wrapper falls back to 24
/// layers (NDJSON key <see cref="FallbackKey"/>) and speaks a French line. <c>ja</c>: the plugin refuses the
/// start before the installer runs. Runs only after <c>engine:pocket</c> passed; the layers go back from
/// <see cref="OriginalMark"/> (<c>layers|steps24|steps6</c>) on every path, a reload clears the override.
/// </summary>
public sealed class E2ePocketLanguagePart
{
    public const string PartId = "options:pocket-language";
    public const string OriginalMark = "options-pocket-language-original";
    public const string FallbackKey = "pocket.layers_fallback";

    private const string PocketId = "pocket";
    private const int FallbackLayers = 6;
    private static readonly EKEventId EventId = new(0, TextSource.Backend);

    private readonly IEchokrauTtsInstanceService _engine;
    private readonly Configuration _config;
    private readonly E2eEngineWait _wait;
    private readonly IE2eWrapperHttp _http;
    private readonly Func<string, IE2eWrapperLog> _wrapperLog;
    private readonly INpcDataService _npcData;
    private readonly Func<int, CancellationToken, Task<bool>> _portOpen;
    private readonly TimeSpan _readyWait;
    private readonly TimeSpan _portWait;
    private readonly TimeSpan _poll;

    public E2ePocketLanguagePart(IEchokrauTtsInstanceService engine, Configuration config, E2eEngineWait wait,
        IE2eWrapperHttp http, Func<string, IE2eWrapperLog> wrapperLog, INpcDataService npcData,
        Func<int, CancellationToken, Task<bool>>? portOpen = null, TimeSpan? readyWait = null, TimeSpan? portWait = null,
        TimeSpan? pollInterval = null)
    {
        _engine = engine;
        _config = config;
        _wait = wait;
        _http = http;
        _wrapperLog = wrapperLog;
        _npcData = npcData;
        _portOpen = portOpen ?? E2eSelfReload.IsPortOpenAsync;
        _readyWait = readyWait ?? EngineStage.ReadyWait;
        _portWait = portWait ?? E2eSelfReload.DefaultPortWait;
        _poll = pollInterval ?? TimeSpan.FromSeconds(1);
    }

    /// <summary>Two ready waits (fr, put back), three port waits and a few minutes for the French line.</summary>
    public TimeSpan Timeout => _readyWait * 2 + _portWait * 3 + TimeSpan.FromMinutes(5);

    /// <summary>What the part saw; judged by <see cref="Judge"/>.</summary>
    public sealed record Facts(E2eInstallerLog.ModeLine? FrMode, IReadOnlySet<string> FrKeys, long FrAudioBytes,
        string? FrGenerationError, bool JaBlocked, string JaFailure, string JaExpectedFailure, int JaModeLines, bool JaPortOpen);

    public async Task<SelfTestResult> RunAsync(E2eContext ctx, CancellationToken ct)
    {
        if (ctx.State.ResultOf(EngineStage.PartId(PocketId))?.Outcome != SelfTestOutcome.Pass)
            return SelfTestResult.Skip("Engine pocket did not pass in this run.");

        var data = _config.EchokrauTts;
        var engineBefore = data.TtsBackendArg;
        ctx.State.Marks[OriginalMark] = string.Join("|",
            new[] { data.PocketLayers, data.PocketDecodeSteps24, data.PocketDecodeSteps6 }.Select(v => v.ToString(CultureInfo.InvariantCulture)));
        ctx.Save();

        SelfTestResult result;
        try
        {
            var (facts, error) = await ObserveAsync(ctx, ct).ConfigureAwait(false);
            result = error != null ? SelfTestResult.Fail(error) : Judge(facts!);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = SelfTestResult.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _engine.SetClientLanguageOverride(null);
        }

        var restored = await PutBackAsync(ctx, engineBefore, ct).ConfigureAwait(false);
        return result.Outcome == SelfTestOutcome.Pass && restored.Error == null
            ? SelfTestResult.Pass($"{result.Detail}; {restored.Note}")
            : SelfTestResult.Fail($"{result.Detail}{(restored.Error == null ? "" : $"; {restored.Error}")} | {restored.Note}");
    }

    private async Task<(Facts? Facts, string? Error)> ObserveAsync(E2eContext ctx, CancellationToken ct)
    {
        var log = _wrapperLog(ctx.Request.InstallRoot);

        if (await StopAsync(ct).ConfigureAwait(false) is { } stopError) return (null, $"fr: {stopError}");
        _engine.SetClientLanguageOverride("fr");
        _engine.SetPocketLayers(FallbackLayers);
        var frMark = log.Mark();
        _engine.StartInstance();
        if (await _wait.WaitForReadyAsync(ctx, "pocket fr", _readyWait, ct).ConfigureAwait(false) is { } readyError)
            return (null, $"fr: {readyError}");
        var frLines = log.Since(frMark);
        var (bytes, genError) = await GenerateFrenchAsync(ctx, ct).ConfigureAwait(false);
        ctx.Progress($"pocket fr: {bytes} B of audio{(genError == null ? "" : $" ({genError})")}");

        if (await StopAsync(ct).ConfigureAwait(false) is { } jaStopError) return (null, $"ja: {jaStopError}");
        _engine.SetClientLanguageOverride("ja");
        var jaMark = log.Mark();
        _engine.StartInstance();
        var jaBlocked = _engine.ConfiguredEngineBlockedByLanguage;
        var jaFailure = _engine.LaunchFailure ?? "";
        var jaModeLines = E2eInstallerLog.WrapperModeLines(log.Since(jaMark)).Count;
        var jaPortOpen = await _portOpen(Port(), ct).ConfigureAwait(false);
        var name = TtsEngineAvailability.Find(_engine.AvailableEngines, PocketId)?.Name ?? PocketId;

        return (new Facts(E2eInstallerLog.WrapperModeLines(frLines).LastOrDefault(), E2eInstallerLog.NdjsonKeys(frLines), bytes, genError,
            jaBlocked, jaFailure, EchokrauTtsInstanceService.LanguageBlockedStatus(name, "ja"), jaModeLines, jaPortOpen), null);
    }

    /// <summary>One French line straight to the wrapper (no cache), read to its end; the bytes, or why none.</summary>
    private async Task<(long Bytes, string? Error)> GenerateFrenchAsync(E2eContext ctx, CancellationToken ct)
    {
        if (LiveGeneration.PickTestVoice(_npcData) is not { } voice) return (0, "no enabled voice to generate with");
        using var call = await _http.StartTtsAsync(voice.BackendVoice, $"{Constants.TESTMESSAGEFR} {ctx.Request.Id}.", true, ct)
            .ConfigureAwait(false);
        if (call == null) return (0, "the wrapper refused /tts");
        await call.ReadToEndAsync(ct).ConfigureAwait(false);
        return (call.BytesRead, null);
    }

    /// <summary>Stops the engine and waits until its port is closed; null when it is, else why not.</summary>
    private async Task<string?> StopAsync(CancellationToken ct)
    {
        _engine.StopInstance(EventId);
        var port = Port();
        var deadline = DateTime.UtcNow + _portWait;
        while (await _portOpen(port, ct).ConfigureAwait(false))
        {
            if (DateTime.UtcNow >= deadline)
                return $"port {port} still answers after stopping the engine ({_portWait.TotalSeconds:0} s)";
            await Task.Delay(_poll, ct).ConfigureAwait(false);
        }
        return null;
    }

    /// <summary>Layers from the mark, the engine of the part start, then one restart to ready.</summary>
    private async Task<(string? Error, string Note)> PutBackAsync(E2eContext ctx, string engineBefore, CancellationToken ct)
    {
        var notes = new List<string>();
        var data = _config.EchokrauTts;
        if (ctx.State.Marks.TryGetValue(OriginalMark, out var value))
        {
            var v = value.Split('|').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            (data.PocketLayers, data.PocketDecodeSteps24, data.PocketDecodeSteps6) = (v[0], v[1], v[2]);
            notes.Add($"{v[0]} layers, steps {v[1]}/{v[2]}");
        }
        if (!string.Equals(data.TtsBackendArg, engineBefore, StringComparison.Ordinal))
        {
            data.TtsEngine = engineBefore;
            notes.Add($"engine {engineBefore}");
        }
        _config.Save();
        notes.Add("client language");

        if (_engine.InstanceRunning || _engine.InstanceStarting) _engine.StopInstance(EventId);
        _engine.StartInstance();
        var ready = await _wait.WaitForReadyAsync(ctx, "pocket put-back", _readyWait, ct).ConfigureAwait(false);
        ctx.State.Marks.Remove(OriginalMark);
        ctx.Save();
        notes.Add(ready == null ? "restarted" : "restart failed");
        return (ready == null ? null : $"put back: {ready}", "put back: " + string.Join(", ", notes));
    }

    private int Port()
    {
        return Uri.TryCreate(_config.EchokrauTts.BaseUrl, UriKind.Absolute, out var uri) ? uri.Port : E2eSelfReload.DefaultEnginePort;
    }

    internal static SelfTestResult Judge(Facts f)
    {
        var problems = new List<string>();
        var expect = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ttsBackend"] = PocketId,
            ["language"] = "fr",
            ["pocketLayers"] = FallbackLayers.ToString(CultureInfo.InvariantCulture),
        };
        if (E2eInstallerLog.Mismatch(f.FrMode, expect) is { } mismatch) problems.Add($"fr: {mismatch}");
        if (!f.FrKeys.Contains(FallbackKey)) problems.Add($"fr: no NDJSON event with key {FallbackKey} after the restart");
        if (f.FrAudioBytes <= 0)
            problems.Add($"fr: the French line has no audio{(f.FrGenerationError == null ? "" : $" ({f.FrGenerationError})")}");
        if (!f.JaBlocked) problems.Add("ja: the start was not blocked by the language");
        if (!string.Equals(f.JaFailure, f.JaExpectedFailure, StringComparison.Ordinal))
            problems.Add($"ja: launch failure '{f.JaFailure}', expected '{f.JaExpectedFailure}'");
        if (f.JaModeLines > 0)
            problems.Add($"ja: the installer started anyway ({f.JaModeLines} Mode line{(f.JaModeLines == 1 ? "" : "s")} after the mark)");
        if (f.JaPortOpen) problems.Add("ja: port still answers after the refused start");

        return problems.Count > 0
            ? SelfTestResult.Fail(string.Join("; ", problems))
            : SelfTestResult.Pass($"fr: Mode language=fr pocketLayers={FallbackLayers}, key {FallbackKey}, French line {f.FrAudioBytes} B; " +
                                  $"ja: refused before the start ({f.JaFailure}), no Mode line, port closed");
    }

}
