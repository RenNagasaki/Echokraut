using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Services.SelfTest.Checks;
using Echokraut.Services.SelfTest.E2e.Stages;
using Echokraut.Helper.Functional;
using Echotools.Logging.Enums;

namespace Echokraut.Services.SelfTest.E2e.Scenarios;

/// <summary>
/// Narrator voice (test plan R5): pick a voice (what "Use as narrator voice" stores) → a line without a speaker
/// uses it → plugin reload (<see cref="E2eSelfReload"/>; the stage restarts and this scenario resumes from
/// <see cref="PhaseMark"/>) → still picked → unpicked → the shipped <c>Narrator.wav</c> → picked again but the
/// voice switched off → <c>Narrator.wav</c>; without a flagged <c>Narrator.wav</c> both keep the pick.
/// <see cref="NarratorVoicePolicy.Resolve"/> is asserted next to every
/// line. The original pick and the voice's enabled state are put back.
/// </summary>
public sealed class NarratorScenario : E2eScenario
{
    public const string PhaseMark = "narrator";
    public const string OriginalMark = "narrator-original";
    public const string PickMark = "narrator-pick";
    public const string ReloadMark = "narrator-reload";
    public const string RowMark = "narrator-row";
    internal const string RowVoicePrefix = "voice:";
    internal const string RowAbsent = "absent";
    internal const string Picked = "picked";
    internal static readonly TimeSpan EngineReadyWait = TimeSpan.FromMinutes(10);

    private readonly Configuration _config;
    private readonly INpcDataService _npcData;
    private readonly IDatabaseService _db;
    private readonly IAudioPlaybackService _playback;
    private readonly E2eSelfTestSpeaker _speaker;
    private readonly E2eSelfReload? _reload;
    private readonly E2eEngineWait? _engineWait;

    public NarratorScenario(Configuration config, INpcDataService npcData, IDatabaseService db, IAudioPlaybackService playback,
        E2eSelfTestSpeaker speaker, E2eSelfReload? reload, E2eEngineWait? engineWait)
    {
        _config = config;
        _npcData = npcData;
        _db = db;
        _playback = playback;
        _speaker = speaker;
        _reload = reload;
        _engineWait = engineWait;
    }

    public override string Id => "narrator";
    public override TimeSpan Timeout => EngineReadyWait + (_reload?.StageTimeout ?? TimeSpan.Zero) + TimeSpan.FromMinutes(2);

    /// <summary>The voice to pick: enabled and not the flagged default, so every step can tell them apart.</summary>
    internal static EchokrautVoice? Candidate(IEnumerable<EchokrautVoice> voices) =>
        voices.FirstOrDefault(v => v.IsEnabled && !v.IsDefault);

    public override async Task<SelfTestResult> RunAsync(E2eContext ctx, CancellationToken ct)
    {
        if (LiveGeneration.SkipIfNone(_config) is { } skip) return skip;
        var marks = ctx.State.Marks;
        marks.Remove(ReloadMark);
        marks.Remove(E2eSelfReload.ReloadRequestedMark);
        marks.TryGetValue(PhaseMark, out var phase);
        var problems = new List<string>();
        try
        {
            if (phase == null)
            {
                var voices = _npcData.GetEchokrautVoices();
                if (Candidate(voices) is not { } pick) return SelfTestResult.Skip("No second voice to pick as narrator.");
                marks[OriginalMark] = _config.NarratorVoice;
                marks[PickMark] = pick.BackendVoice;
                marks[RowMark] = NarratorRow() is { } row ? RowVoicePrefix + row.voice : RowAbsent;
                SetPick(pick.BackendVoice);
                ctx.Save();
                await StepAsync(ctx, "picked", pick.BackendVoice, pick.BackendVoice, problems).ConfigureAwait(false);
                if (problems.Count > 0) return Finish(ctx, problems);
                if (_reload == null) return await AfterRestartAsync(ctx, pick.BackendVoice, "no reload wired", problems, ct).ConfigureAwait(false);

                marks[PhaseMark] = Picked;
                ctx.Save();
                if (await _reload.StopEnginesAsync(ctx, ct).ConfigureAwait(false) is { } busy) return Finish(ctx, [busy]);
                if (await _reload.CloseWindowsAsync(ctx, ct).ConfigureAwait(false) is { } open) return Finish(ctx, [open]);
                var stagePhase = ctx.State.Phase;
                await _reload.RequestReloadAsync(ctx, stagePhase, ReloadMark, ct).ConfigureAwait(false);
                E2eSelfReload.Revert(ctx, stagePhase, ReloadMark);
                return Finish(ctx, [$"no reload within {_reload.ReloadWait.TotalSeconds:0} s after touching the DLL"]);
            }

            var picked = marks.GetValueOrDefault(PickMark) ?? "";
            if (_engineWait != null && await _engineWait.WaitForReadyAsync(ctx, "narrator-reload", EngineReadyWait, ct).ConfigureAwait(false) is { } engine)
                return Finish(ctx, [$"engine after the reload: {engine}"]);
            if (!string.Equals(_config.NarratorVoice, picked, StringComparison.OrdinalIgnoreCase))
                problems.Add($"after the reload the pick is '{_config.NarratorVoice}' instead of '{picked}'");
            return await AfterRestartAsync(ctx, picked, "after the reload", problems, ct).ConfigureAwait(false);
        }
        catch
        {
            if (!marks.ContainsKey(ReloadMark)) Restore(ctx);
            throw;
        }
    }

    private async Task<SelfTestResult> AfterRestartAsync(E2eContext ctx, string picked, string restart, List<string> problems,
        CancellationToken ct)
    {
        var flagged = _npcData.GetEchokrautVoices().FirstOrDefault(v => v.IsDefault)?.BackendVoice;
        await StepAsync(ctx, restart, picked, picked, problems).ConfigureAwait(false);
        // Without a flagged Narrator.wav (voice pack 1.1.0) the nameless row keeps its last voice (decision 2026-12-05).
        var fallbackLine = flagged ?? picked;

        ct.ThrowIfCancellationRequested();
        SetPick(string.Empty);
        await StepAsync(ctx, "unpicked", fallbackLine, flagged, problems).ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();
        SetPick(picked);
        var voice = _npcData.GetEchokrautVoices().FirstOrDefault(v => string.Equals(v.BackendVoice, picked, StringComparison.OrdinalIgnoreCase));
        if (voice == null) problems.Add($"voice '{picked}' is gone");
        else
        {
            voice.IsEnabled = false;
            _npcData.SaveVoice(voice);
            await StepAsync(ctx, "picked but switched off", fallbackLine, flagged, problems).ConfigureAwait(false);
        }
        if (problems.Count > 0) return Finish(ctx, problems);
        return Finish(ctx, problems, flagged == null
            ? $"'{picked}' narrates when picked and {restart}; no Narrator.wav in the voice pack, so unpicked and switched off it keeps narrating."
            : $"'{picked}' narrates when picked and {restart}; unpicked and switched off '{flagged}' takes over.");
    }

    /// <summary>One line without a speaker: the policy must resolve <paramref name="expectedPolicy"/> and the queued
    /// line must use <paramref name="expected"/>. The clip row the line logged is deleted again.</summary>
    private async Task StepAsync(E2eContext ctx, string step, string expected, string? expectedPolicy, List<string> problems)
    {
        var policy = NarratorVoicePolicy.Resolve(_npcData.GetEchokrautVoices(), _config.NarratorVoice)?.BackendVoice;
        if (!string.Equals(policy, expectedPolicy, StringComparison.OrdinalIgnoreCase))
            problems.Add($"{step}: policy resolves '{policy ?? "nothing"}' instead of '{expectedPolicy ?? "nothing"}'");
        // AddonTalk, not VoiceTest: VoiceTest maps to no character list, so every line would be a new row with a random voice.
        var speech = await _speaker.SendAsync(TextSource.AddonTalk, _speaker.TestText, speakerName: string.Empty).ConfigureAwait(false);
        _playback.ClearQueue(TextSource.AddonTalk);
        if (speech.Queued is { VoiceClipId: > 0, LoadedLocally: false } logged) DeleteClip(ctx, logged.VoiceClipId);
        if (speech.Queued is not { } message) problems.Add($"{step}: narrator line not queued ({speech.WhyNotQueued()})");
        else if (!string.Equals(message.Speaker?.voice, expected, StringComparison.OrdinalIgnoreCase))
            problems.Add($"{step}: narrator line uses '{message.Speaker?.voice}' instead of '{expected}'");
    }

    /// <summary>Listed in CreatedIds first, so the cleanup stage still deletes it if the delete fails.</summary>
    private void DeleteClip(E2eContext ctx, int clipId)
    {
        var id = CleanupStage.ClipPrefix + clipId;
        if (!ctx.State.CreatedIds.Contains(id)) ctx.State.CreatedIds.Add(id);
        ctx.Save();
        _db.DeleteVoiceClip(clipId);
        ctx.State.CreatedIds.Remove(id);
        ctx.Save();
    }

    /// <summary>The persisted character row nameless lines of the client language use.</summary>
    private NpcMapData? NarratorRow() =>
        _npcData.MappedNpcs.FirstOrDefault(n => string.IsNullOrEmpty(n.Name) && n.Language == _speaker.Language);

    private void SetPick(string key)
    {
        _config.NarratorVoice = key;
        _config.Save();
    }

    private SelfTestResult Finish(E2eContext ctx, IReadOnlyList<string> problems, string? passDetail = null)
    {
        Restore(ctx);
        return problems.Count == 0 ? SelfTestResult.Pass(passDetail ?? "ok.") : SelfTestResult.Fail(string.Join("; ", problems) + ".");
    }

    /// <summary>Original pick back, the picked voice enabled again, the narrator row as it was (voice back, or removed
    /// when the scenario created it), marks gone.</summary>
    private void Restore(E2eContext ctx)
    {
        var marks = ctx.State.Marks;
        if (marks.TryGetValue(PickMark, out var picked)
            && _npcData.GetEchokrautVoices().FirstOrDefault(v => string.Equals(v.BackendVoice, picked, StringComparison.OrdinalIgnoreCase)) is { IsEnabled: false } voice)
        {
            voice.IsEnabled = true;
            _npcData.SaveVoice(voice);
        }
        if (marks.TryGetValue(OriginalMark, out var original)) SetPick(original);
        if (marks.TryGetValue(RowMark, out var rowBefore) && NarratorRow() is { } row)
        {
            if (rowBefore == RowAbsent) _npcData.RemoveCharacter(row);
            else if (rowBefore.StartsWith(RowVoicePrefix, StringComparison.Ordinal))
            {
                row.voice = rowBefore[RowVoicePrefix.Length..];
                _npcData.SaveCharacter(row);
            }
        }
        marks.Remove(RowMark);
        marks.Remove(PhaseMark);
        marks.Remove(OriginalMark);
        marks.Remove(PickMark);
        ctx.Save();
    }
}
