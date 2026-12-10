using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;

namespace Echokraut.Services.SelfTest.E2e.Scenarios;

/// <summary>
/// Engine switch AllTalk -> EchokrauTTS (test plan R5, the half with a running local AllTalk): a stub AllTalk
/// (<see cref="E2eAllTalkStub"/>) is started through the real installer <c>start</c> mode, then the same call as
/// the engine dropdown (<see cref="ITtsVoiceSyncService.SwitchEngine"/>) must stop it - not running, port closed,
/// no stub or <c>start</c> installer process - judged BEFORE EchokrauTTS starts again, because an EchokrauTTS
/// start kills AllTalk anyway (installer pipe <c>shutdown</c>, wrapper sweep). Needs a running local EchokrauTTS.
/// </summary>
public sealed class AllTalkSwitchScenario : E2eScenario
{
    /// <summary>The originals of the nested <c>Alltalk</c> options (<see cref="E2eOptions"/> covers top-level ones only).</summary>
    internal const string OriginalMark = "alltalk-switch-original";
    internal const string EngineLabel = "alltalk-switch:ek";
    internal static readonly TimeSpan ReadyWait = TimeSpan.FromSeconds(60);
    internal static readonly TimeSpan StopWait = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan EngineReadyWait = TimeSpan.FromMinutes(10);
    private const int RemoveAttempts = 10;

    private static readonly JsonSerializerOptions MarkJson = new() { Converters = { new JsonStringEnumConverter() } };

    private readonly Configuration _config;
    private readonly ITtsVoiceSyncService _voiceSync;
    private readonly IAlltalkInstanceService _allTalk;
    private readonly IEchokrauTtsInstanceService _engine;
    private readonly E2eEngineWait _engineWait;
    private readonly Func<int, CancellationToken, Task<bool>> _portOpen;
    private readonly Func<string, E2eAllTalkProcesses> _processes;
    private readonly TimeProvider _time;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <param name="processes">Counts what is left for the stub folder it gets (see <see cref="E2eAllTalkProcesses"/>).</param>
    public AllTalkSwitchScenario(Configuration config, ITtsVoiceSyncService voiceSync, IAlltalkInstanceService allTalk,
        IEchokrauTtsInstanceService engine, E2eEngineWait engineWait, Func<int, CancellationToken, Task<bool>> portOpen,
        Func<string, E2eAllTalkProcesses> processes, TimeProvider? time = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _config = config;
        _voiceSync = voiceSync;
        _allTalk = allTalk;
        _engine = engine;
        _engineWait = engineWait;
        _portOpen = portOpen;
        _processes = processes;
        _time = time ?? TimeProvider.System;
        _delay = delay ?? ((d, ct) => Task.Delay(d, _time, ct));
    }

    public override string Id => "alltalk-switch";
    public override TimeSpan Timeout => ReadyWait + StopWait + EngineReadyWait + TimeSpan.FromMinutes(2);

    public sealed record StopSnapshot(bool AllTalkRunning, bool PortOpen, E2eAllTalkProcesses Processes);

    private sealed record Originals(AlltalkInstanceType InstanceType, bool LocalInstall);

    public override async Task<SelfTestResult> RunAsync(E2eContext ctx, CancellationToken ct)
    {
        if (_config.BackendSelection != TTSBackends.EchokrauTTS || _config.EchokrauTts.InstanceType != AlltalkInstanceType.Local
            || !_engine.InstanceRunning)
            return SelfTestResult.Skip("Needs a running local EchokrauTTS engine.");

        var root = _config.TtsInstallRoot;
        var (port, blocker) = E2eAllTalkStub.Check(root, _config.Alltalk.BaseUrl);
        if (blocker != null) return SelfTestResult.Skip(char.ToUpperInvariant(blocker[0]) + blocker[1..] + ".");
        if (E2eAllTalkStub.FindPython(root) is not { } python)
            return SelfTestResult.Skip("No python.exe under echokrautts\\.venv*\\Scripts for the AllTalk stub.");
        if (E2eAllTalkStub.Refusal(root) is { } refused) return SelfTestResult.Skip(refused + ".");

        Record(ctx);
        var problems = new List<string>();
        var ekStarted = false;
        try
        {
            ekStarted = await SwitchAsync(ctx, root, port, python, problems, ct).ConfigureAwait(false);
        }
        finally
        {
            await PutBackAsync(ctx, root, problems, ekStarted, ct).ConfigureAwait(false);
        }
        return problems.Count == 0
            ? SelfTestResult.Pass($"AllTalk stub ready on port {port}; switch to EchokrauTTS stopped it: not running, port closed, "
                + "no stub or 'start' installer process; EchokrauTTS ready again. SwitchEngine copies the voice samples both ways.")
            : SelfTestResult.Fail($"{string.Join("; ", problems)} | AllTalk stub on port {port}. SwitchEngine copies the voice samples both ways.");
    }

    /// <summary>Everything a crash leaves behind is listed before the first change (cleanup reads it).</summary>
    private void Record(E2eContext ctx)
    {
        var state = ctx.State;
        if (!state.CreatedIds.Contains(E2eAllTalkStub.CreatedId)) state.CreatedIds.Add(E2eAllTalkStub.CreatedId);
        if (!state.Marks.ContainsKey(OriginalMark))
            state.Marks[OriginalMark] = JsonSerializer.Serialize(
                new Originals(_config.Alltalk.InstanceType, _config.Alltalk.LocalInstall), MarkJson);
        E2eOptions.Set(state, _config, nameof(Configuration.BackendSelection), _config.BackendSelection);
        ctx.Save();
    }

    /// <returns>True when it started EchokrauTTS again and waited for it.</returns>
    private async Task<bool> SwitchAsync(E2eContext ctx, string root, int port, string python, List<string> problems, CancellationToken ct)
    {
        if (E2eAllTalkStub.Write(root, port, python) is { } refused)
        {
            problems.Add(refused);
            return false;
        }
        E2eAllTalkStub.RemoveReadyFile(root);
        _config.Alltalk.InstanceType = AlltalkInstanceType.Local;
        _config.Alltalk.LocalInstall = true;

        ctx.Progress("switching to AllTalk (stub)");
        await Task.Run(() => _voiceSync.SwitchEngine(TTSBackends.Alltalk), ct).ConfigureAwait(false);
        if (_config.BackendSelection != TTSBackends.Alltalk)
            problems.Add($"engine is {_config.BackendSelection} after the switch to AllTalk");
        await Task.Run(_allTalk.StartInstance, ct).ConfigureAwait(false);
        if (!await AllTalkReadyAsync(port, ct).ConfigureAwait(false))
        {
            problems.Add($"AllTalk stub not ready within {ReadyWait.TotalSeconds:0} s (AlltalkInstanceService.StartInstance polls "
                + "Ready.txt without a timeout, an existing limitation)");
            return false;
        }

        ctx.Progress("switching to EchokrauTTS");
        await Task.Run(() => _voiceSync.SwitchEngine(TTSBackends.EchokrauTTS), ct).ConfigureAwait(false);
        var stopped = await WaitStoppedAsync(port, E2eAllTalkStub.Folder(root), ct).ConfigureAwait(false);
        problems.AddRange(JudgeStop(stopped, port));

        if (await StartEngineAsync(ctx, ct).ConfigureAwait(false) is { } error)
            problems.Add($"EchokrauTTS not ready after the switch: {error}");
        return true;
    }

    private async Task<bool> AllTalkReadyAsync(int port, CancellationToken ct)
    {
        var deadline = _time.GetUtcNow() + ReadyWait;
        while (true)
        {
            if (_allTalk.InstanceRunning && await _portOpen(port, ct).ConfigureAwait(false)) return true;
            if (_time.GetUtcNow() >= deadline) return false;
            await _delay(Poll, ct).ConfigureAwait(false);
        }
    }

    private async Task<StopSnapshot> WaitStoppedAsync(int port, string stubFolder, CancellationToken ct)
    {
        var deadline = _time.GetUtcNow() + StopWait;
        while (true)
        {
            var snapshot = new StopSnapshot(_allTalk.InstanceRunning, await _portOpen(port, ct).ConfigureAwait(false), _processes(stubFolder));
            if (JudgeStop(snapshot, port).Count == 0 || _time.GetUtcNow() >= deadline) return snapshot;
            await _delay(Poll, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Every leftover of the stopped AllTalk, empty when it is gone.</summary>
    internal static IReadOnlyList<string> JudgeStop(StopSnapshot s, int port)
    {
        var problems = new List<string>();
        var after = $"{StopWait.TotalSeconds:0} s after the switch to EchokrauTTS";
        if (s.AllTalkRunning) problems.Add($"AllTalk still running {after}");
        if (s.PortOpen) problems.Add($"AllTalk port {port} still open {after}");
        if (s.Processes.StubProcesses > 0) problems.Add($"{s.Processes.StubProcesses} process(es) naming the stub folder left");
        if (s.Processes.StartInstallers > 0) problems.Add($"{s.Processes.StartInstallers} installer process(es) started with 'start' left");
        return problems;
    }

    private async Task<string?> StartEngineAsync(E2eContext ctx, CancellationToken ct)
    {
        ctx.Progress("starting EchokrauTTS");
        if (!_engine.InstanceRunning && !_engine.InstanceStarting)
            await Task.Run(_engine.StartInstance, ct).ConfigureAwait(false);
        return await _engineWait.WaitForReadyAsync(ctx, EngineLabel, EngineReadyWait, ct).ConfigureAwait(false);
    }

    private async Task PutBackAsync(E2eContext ctx, string root, List<string> problems, bool ekStarted, CancellationToken ct)
    {
        var eventId = new EKEventId(0, TextSource.None);
        if (_allTalk.InstanceRunning || _allTalk.InstanceStarting) _allTalk.StopInstance(eventId);
        if (_config.BackendSelection != TTSBackends.EchokrauTTS)
            await Task.Run(() => _voiceSync.SwitchEngine(TTSBackends.EchokrauTTS)).ConfigureAwait(false);

        if (await RemoveStubAsync(root, ct).ConfigureAwait(false) is { } notRemoved) problems.Add(notRemoved);
        else ctx.State.CreatedIds.Remove(E2eAllTalkStub.CreatedId);
        try
        {
            E2eAllTalkStub.RemoveReadyFile(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add($"Ready.txt not removed: {ex.Message}");
        }
        RestoreAllTalkOptions(ctx.State, _config);
        E2eOptions.Restore(ctx.State, _config, [nameof(Configuration.BackendSelection)]);
        ctx.Save();

        if (!ekStarted && !ct.IsCancellationRequested && await StartEngineAsync(ctx, ct).ConfigureAwait(false) is { } error)
            problems.Add($"EchokrauTTS not ready again: {error}");
    }

    /// <summary>Null when the stub is gone; a just-killed python may still hold its files for a moment.</summary>
    private async Task<string?> RemoveStubAsync(string root, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return E2eAllTalkStub.Remove(root) == E2eAllTalkStub.Removal.RefusedNoMarker
                    ? $"{E2eAllTalkStub.Folder(root)} lost its {E2eAllTalkStub.MarkerFile}, not removed"
                    : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= RemoveAttempts || ct.IsCancellationRequested) return $"stub folder not removed: {ex.Message}";
            }
            await _delay(Poll, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Puts <c>Alltalk.InstanceType</c> and <c>Alltalk.LocalInstall</c> back from <see cref="OriginalMark"/> and drops the
    /// mark; false when there was none. Also the cleanup's way back after a crash.
    /// </summary>
    public static bool RestoreAllTalkOptions(E2eState state, Configuration config)
    {
        if (!state.Marks.TryGetValue(OriginalMark, out var json)) return false;
        if (JsonSerializer.Deserialize<Originals>(json, MarkJson) is { } originals)
        {
            config.Alltalk.InstanceType = originals.InstanceType;
            config.Alltalk.LocalInstall = originals.LocalInstall;
        }
        state.Marks.Remove(OriginalMark);
        return true;
    }
}
