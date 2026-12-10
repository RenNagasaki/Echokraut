using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Echokraut.Services.SelfTest.Checks;
using Echokraut.Services.SelfTest.E2e.Stages;
using Echotools.Logging.Enums;

namespace Echokraut.Services.SelfTest.E2e.Scenarios;

/// <summary>
/// The in-dialog voice dropdown's data (<see cref="DialogVoiceDropdown"/>, what <c>DialogTalkController</c> shows) for the
/// throwaway speaker: (a) a copy of a voice-pack WAV the speaker already fits appears after "reload voices", (b) is gone
/// after it is deleted and reloaded while the selection stays the assigned voice, (c) a voice set through
/// <see cref="INpcDataService.SaveCharacter"/> (the VCM Edit Character path) becomes the selection. The speaker and the
/// copy are in <see cref="E2eState.CreatedIds"/> before they exist; the original voice is put back and both are removed.
/// </summary>
public sealed class DialogVoiceDropdownScenario : E2eScenario
{
    internal const string CopyPrefix = "EkE2EDropdown";

    private readonly Configuration _config;
    private readonly IBackendService _backend;
    private readonly INpcDataService _npcData;
    private readonly IAudioPlaybackService _playback;
    private readonly E2eSelfTestSpeaker _speaker;

    public DialogVoiceDropdownScenario(Configuration config, IBackendService backend, INpcDataService npcData,
        IAudioPlaybackService playback, E2eSelfTestSpeaker speaker)
    {
        _config = config;
        _backend = backend;
        _npcData = npcData;
        _playback = playback;
        _speaker = speaker;
    }

    public override string Id => "dialog-voice-dropdown";
    public override TimeSpan Timeout => TimeSpan.FromMinutes(2);

    /// <summary>The engine's voices folder under the install root; null when the engine is not local.</summary>
    internal static string? VoicesFolder(Configuration config, string installRoot)
    {
        if (config.ActiveInstanceType != AlltalkInstanceType.Local) return null;
        return config.BackendSelection == TTSBackends.Alltalk
            ? TtsPaths.AllTalkVoices(installRoot)
            : TtsPaths.EchokrauTtsSamples(installRoot);
    }

    /// <summary>
    /// A top-level voice-pack WAV the speaker fits by its gender/race tokens. Its copy keeps only those two tokens
    /// (<see cref="CopyName"/>), so it never carries an <c>NPC</c> token: removing an NPC voice would make
    /// <c>MapVoices</c> move its users to a random other NPC voice.
    /// </summary>
    internal static EchokrautVoice? Source(IEnumerable<EchokrautVoice> voices, NpcMapData npc, string folder) =>
        voices.FirstOrDefault(v => v is { IsEnabled: true, IsDefault: false }
            && !v.BackendVoice.Contains(CopyPrefix, StringComparison.Ordinal)
            && Path.GetFileName(v.BackendVoice) == v.BackendVoice
            && v.BackendVoice.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
            && v.BackendVoice.Split('_').Length >= 3
            && v.IsSelectable(string.Empty, npc.Gender, npc.Race, npc.BodyType)
            && File.Exists(Path.Combine(folder, v.BackendVoice)));

    /// <summary>Gender and race segments of the source (the tokens MapVoices reads), a name unique to the run.</summary>
    internal static string CopyName(string source, string runId)
    {
        var parts = Path.GetFileNameWithoutExtension(source).Split('_');
        var suffix = new string(runId.Where(char.IsLetterOrDigit).ToArray());
        return $"{parts[0]}_{parts[1]}_{CopyPrefix}{suffix}.wav";
    }

    public override async Task<SelfTestResult> RunAsync(E2eContext ctx, CancellationToken ct)
    {
        if (LiveGeneration.SkipIfNone(_config) is { } skip) return skip;
        if (VoicesFolder(_config, ctx.Request.InstallRoot) is not { } folder)
            return SelfTestResult.Skip("The voices folder is only local with a local engine.");

        var characterId = CleanupStage.CharacterPrefix + PipelineCheck.SpeakerName;
        ctx.State.CreatedIds.Add(characterId);
        ctx.Save();
        SelfTestSpeech? speech = null;
        string? copyPath = null;
        string? original = null;
        NpcMapData? npc = null;
        var notes = new List<string>();
        try
        {
            speech = await _speaker.SendAsync(TextSource.AddonTalk, _speaker.TestText).ConfigureAwait(false);
            _playback.ClearQueue(TextSource.AddonTalk);
            if (speech.Speaker is not { } speaker || speech.Queued == null)
                return SelfTestResult.Fail($"Speaker line not queued ({speech.WhyNotQueued()}).");
            npc = speaker;
            if (GiveProfile(npc) is { } profile) notes.Add(profile);
            original = npc.voice;

            if (Source(_npcData.GetEchokrautVoices(), npc, folder) is not { } source)
                return SelfTestResult.Skip($"No voice fits '{npc}' to copy.");
            var copy = CopyName(source.BackendVoice, ctx.State.Id);
            copyPath = Path.Combine(folder, copy);
            ctx.State.CreatedIds.Add(CleanupStage.WavPrefix + copyPath);
            ctx.Save();
            File.Copy(Path.Combine(folder, source.BackendVoice), copyPath, overwrite: true);

            var (r0, k0) = (_npcData.VoicesRevision, DialogVoiceDropdown.For(npc, _npcData.VoicesRevision));
            await VoiceReload.RunAsync(_config, _backend).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var r1 = _npcData.VoicesRevision;
            var added = DialogVoiceDropdown.Build(npc, _npcData.GetEchokrautVoices());
            if (!Offers(added, copy))
                return SelfTestResult.Fail($"add: '{copy}' not offered after the reload (revision {r0} -> {r1}).");
            if (r1 == r0 || DialogVoiceDropdown.For(npc, r1) == k0)
                return SelfTestResult.Fail($"add: '{copy}' offered but the dropdown key did not change (revision {r0} -> {r1}).");
            notes.Add($"add: '{copy}' offered (revision {r0} -> {r1})");

            File.Delete(copyPath);
            await VoiceReload.RunAsync(_config, _backend).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var r2 = _npcData.VoicesRevision;
            var removed = DialogVoiceDropdown.Build(npc, _npcData.GetEchokrautVoices());
            if (Offers(removed, copy))
                return SelfTestResult.Fail($"remove: '{copy}' still offered after the reload (revision {r1} -> {r2}).");
            if (!string.Equals(npc.voice, original, StringComparison.OrdinalIgnoreCase))
                return SelfTestResult.Fail($"remove: the speaker's voice changed to '{npc.voice}' (was '{original}').");
            var kept = VoiceOptionList.LabelForKey(removed.Voices, original);
            if (kept.Length == 0 || removed.Selected != kept)
                return SelfTestResult.Fail($"remove: selection '{removed.Selected}', expected the assigned voice '{original}'.");
            notes.Add($"remove: gone (revision {r1} -> {r2}), selection '{removed.Selected}' kept");

            var narrator = NarratorVoicePolicy.Resolve(_npcData.GetEchokrautVoices(), _config.NarratorVoice)?.BackendVoice;
            var target = VoiceReassignScenario.Other(npc.Voices ?? [], npc, original, narrator, _backend.IsVoiceFittingForNpc);
            if (target == null)
                return SelfTestResult.Skip($"{string.Join("; ", notes)}; VCM: no second selectable voice fits '{npc.Name}'.");
            var before = DialogVoiceDropdown.For(npc, r2);
            npc.Voice = target;
            _npcData.SaveCharacter(npc);
            var after = DialogVoiceDropdown.For(npc, _npcData.VoicesRevision);
            var picked = DialogVoiceDropdown.Build(npc, _npcData.GetEchokrautVoices());
            var index = picked.Voices.FindIndex(v => string.Equals(v.BackendVoice, target.BackendVoice, StringComparison.OrdinalIgnoreCase));
            if (after == before)
                return SelfTestResult.Fail($"VCM: the dropdown key did not change after '{target.BackendVoice}' was saved.");
            if (index < 0 || picked.Selected != picked.Labels[index])
                return SelfTestResult.Fail($"VCM: selection '{picked.Selected}' after '{target.BackendVoice}' was saved.");
            notes.Add($"VCM: '{original}' -> '{target.BackendVoice}' selected as '{picked.Selected}'");
            return SelfTestResult.Pass(string.Join("; ", notes) + ".");
        }
        finally
        {
            await CleanUpAsync(ctx, npc, original, copyPath, speech).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The throwaway self-test speaker has no game object, so no gender or race, and no pack voice fits it
    /// (run 20261207-095006). It gets Male Hyur and a fitting voice, a random-pool one when there is one.
    /// </summary>
    private string? GiveProfile(NpcMapData npc)
    {
        if (npc.Gender != Genders.None && npc.Race != NpcRaces.Unknown) return null;
        var all = _npcData.GetEchokrautVoices();
        bool Fits(EchokrautVoice v) => v is { IsEnabled: true, IsDefault: false }
            && !v.BackendVoice.Contains(CopyPrefix, StringComparison.Ordinal)
            && v.IsSelectable(string.Empty, Genders.Male, NpcRaces.Hyur, npc.BodyType);
        var voice = all.FirstOrDefault(v => Fits(v) && v.BackendVoice.Contains("NPC", StringComparison.Ordinal))
                    ?? all.FirstOrDefault(Fits);
        if (voice == null) return null;
        npc.Gender = Genders.Male;
        npc.Race = NpcRaces.Hyur;
        npc.RaceStr = nameof(NpcRaces.Hyur);
        npc.voice = voice.BackendVoice;
        npc.Voices = all.FindAll(v => v.IsSelectable(npc.Name, npc.Gender, npc.Race, npc.BodyType));
        _npcData.SaveCharacter(npc);
        return $"profile: Male Hyur, voice '{voice.BackendVoice}'";
    }

    private static bool Offers(DialogVoiceDropdown.Model model, string key) =>
        model.Voices.Exists(v => string.Equals(v.BackendVoice, key, StringComparison.OrdinalIgnoreCase));

    private async Task CleanUpAsync(E2eContext ctx, NpcMapData? npc, string? original, string? copyPath, SelfTestSpeech? speech)
    {
        if (npc != null && original != null && !string.Equals(npc.voice, original, StringComparison.OrdinalIgnoreCase))
        {
            npc.voice = original;
            _npcData.SaveCharacter(npc);
        }
        if (copyPath != null)
        {
            try
            {
                if (File.Exists(copyPath))
                {
                    File.Delete(copyPath);
                    await VoiceReload.RunAsync(_config, _backend).ConfigureAwait(false);
                }
                ctx.State.CreatedIds.Remove(CleanupStage.WavPrefix + copyPath);
            }
            // A copy that cannot be deleted stays in CreatedIds for the cleanup stage.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        _speaker.RemoveTraces(speech);
        ctx.State.CreatedIds.Remove(CleanupStage.CharacterPrefix + PipelineCheck.SpeakerName);
        ctx.Save();
    }
}
