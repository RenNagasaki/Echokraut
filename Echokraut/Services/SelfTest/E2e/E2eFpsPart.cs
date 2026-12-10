using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// Part <c>fps:&lt;engine&gt;</c>: the frame rate of the game while one engine generates and plays the same
/// fixed dialog (about 30 s of audio), after an idle window with the engine loaded. Runs with the queue idle.
/// </summary>
public sealed class E2eFpsPart
{
    public const string PartPrefix = "fps:";
    public const string CompareId = PartPrefix + "compare";

    public static readonly string[] Engines = ["xtts", "qwen-0.6b", "qwen-1.7b"];

    /// <summary>Idle mean at or below this means the game runs throttled (background window, inactive FPS limit).</summary>
    public const double ThrottledFps = 20;

    public static readonly string[] Dialog =
    [
        "The old lighthouse keeper climbed the winding stairs every evening to light the great lamp, long before the first ships appeared on the dark horizon",
        "Down in the harbor the fishermen mended their nets and traded stories about storms that had wrecked entire fleets in the days of their grandfathers",
        "When the fog finally rolled in from the sea, the whole town fell silent and listened for the slow, steady bell that guided every boat safely home",
        "By morning the water was calm again, the gulls circled lazily above the quay, and the keeper blew out the lamp and went to sleep with a smile",
    ];

    private readonly E2eTelemetryProbes _probes;
    private readonly Func<string, IE2eWrapperLog> _wrapperLog;
    private readonly Func<E2eContext, string, CancellationToken, Task<string?>> _speak;
    private readonly Func<TimeSpan, CancellationToken, Task> _idleWait;
    private readonly TimeSpan _logSettle;
    private readonly TimeSpan _poll;
    private readonly Func<bool?>? _backgroundFpsLimited;

    /// <param name="speak">Sends one sentence through the self-test speech path and waits until it played; an error text, or null.</param>
    /// <param name="idleWait">Waits out the idle window; default <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    /// <param name="backgroundFpsLimited">The game's "limit FPS in the background" option (null = unknown). The wrapper
    /// console takes the foreground on every engine start, so with the option on the game is always throttled.</param>
    public E2eFpsPart(E2eTelemetryProbes probes, Func<string, IE2eWrapperLog> wrapperLog,
        Func<E2eContext, string, CancellationToken, Task<string?>> speak, Func<TimeSpan, CancellationToken, Task>? idleWait = null,
        TimeSpan? logSettle = null, TimeSpan? poll = null, Func<bool?>? backgroundFpsLimited = null)
    {
        _backgroundFpsLimited = backgroundFpsLimited;
        _probes = probes;
        _wrapperLog = wrapperLog;
        _speak = speak;
        _idleWait = idleWait ?? Task.Delay;
        _logSettle = logSettle ?? TimeSpan.FromSeconds(10);
        _poll = poll ?? TimeSpan.FromMilliseconds(250);
    }

    /// <summary>Idle window, four sentences with generation time and playback, log settle, and a slow engine's margin.</summary>
    public TimeSpan Timeout => _probes.IdleWindow + TimeSpan.FromMinutes(12) + _logSettle;

    public static string PartId(string engine) => PartPrefix + engine.Trim().ToLowerInvariant();

    /// <summary>A letters-only word, stable per run and engine, appended so the wrapper's cache never answers.</summary>
    internal static string UniqueWord(string? runId, string engine)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{runId}|{engine}"));
        var sb = new StringBuilder();
        for (var i = 0; i < 8; i++) sb.Append((char)('a' + hash[i] % 26));
        return sb.ToString();
    }

    public async Task<SelfTestResult> RunAsync(E2eContext ctx, string engine, CancellationToken ct)
    {
        if (_backgroundFpsLimited?.Invoke() == true)
            return SelfTestResult.Skip("The game's 'limit FPS in the background' is on: the wrapper console takes the foreground " +
                                       "on every engine start, so the game runs throttled. Switch it off for FPS runs.");
        var idleWindow = _probes.Frames.Begin();
        try { await _idleWait(_probes.IdleWindow, ct).ConfigureAwait(false); }
        finally { idleWindow.Stop(); }
        var idle = idleWindow.Stop();
        if (idle.Frames == 0) return SelfTestResult.Fail("no frames in the idle window (the game does not tick).");
        if (idle.MeanFps <= ThrottledFps)
            return SelfTestResult.Skip(string.Create(CultureInfo.InvariantCulture,
                $"throttled: idle {idle.MeanFps:0.#} fps <= {ThrottledFps:0} fps (game in the background or FPS limit)."));

        var log = _wrapperLog(ctx.Request.InstallRoot);
        var mark = log.Mark();
        var word = UniqueWord(ctx.Request.Id, engine);
        var frames = _probes.Frames.Begin();
        var gpu = E2eGpuSampler.Start(_probes.Gpu, _probes.GpuInterval, ct);
        string? error = null;
        E2eFrameStats dialog;
        E2eGpuStats? gpuStats;
        try
        {
            foreach (var sentence in Dialog)
            {
                error = await _speak(ctx, $"{sentence} {word}.", ct).ConfigureAwait(false);
                if (error != null) break;
            }
        }
        finally
        {
            dialog = frames.Stop();
            gpuStats = await gpu.StopAsync().ConfigureAwait(false);
        }

        var tel = new E2eFpsTelemetry { Engine = engine, Idle = idle, Dialog = dialog, Gpu = gpuStats };
        ctx.State.Telemetry.Fps.RemoveAll(e => e.Engine == engine);
        ctx.State.Telemetry.Fps.Add(tel);
        ctx.Save();

        if (error != null) return SelfTestResult.Fail(error);
        if (dialog.Frames == 0) return SelfTestResult.Fail("no frames while the dialog played.");
        var starts = await StartsAsync(log, mark, ct).ConfigureAwait(false);
        if (starts != Dialog.Length)
            return SelfTestResult.Fail($"wrapper log has {starts} of {Dialog.Length} expected tts request start lines (cache hit or lost line).");
        var limit = ctx.State.Telemetry.FreezeLimitMs;
        if (dialog.MaxMs > limit)
            return SelfTestResult.Fail(string.Create(CultureInfo.InvariantCulture,
                $"the game froze ({dialog.MaxMs:0} ms frame > {limit:0} ms) while the dialog was generated; {tel.Summary()}"));
        return SelfTestResult.Pass(tel.Summary());
    }

    private async Task<int> StartsAsync(IE2eWrapperLog log, long mark, CancellationToken ct)
    {
        var until = DateTime.UtcNow + _logSettle;
        while (E2eInstallerLog.TtsStarts(log.Since(mark)) < Dialog.Length && DateTime.UtcNow < until)
            await Task.Delay(_poll, ct).ConfigureAwait(false);
        await Task.Delay(_poll, ct).ConfigureAwait(false);
        return E2eInstallerLog.TtsStarts(log.Since(mark));
    }

    /// <summary><c>fps:compare</c>: one line per measured engine; Skip below two of the three.</summary>
    public static SelfTestResult Compare(E2eTelemetry telemetry)
    {
        var measured = Engines.Select(e => telemetry.Fps.LastOrDefault(f => f.Engine == e)).OfType<E2eFpsTelemetry>().ToList();
        if (measured.Count < 2)
            return SelfTestResult.Skip($"{measured.Count} of {Engines.Length} engines measured, nothing to compare.");
        return SelfTestResult.Pass(string.Join(" | ", measured.Select(m => $"{m.Engine}: {m.Summary()}")));
    }
}
