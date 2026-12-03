using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.DataClasses.Database;
using Echokraut.Enums;

namespace Echokraut.Services;

public interface IVoiceClipManagerService
{
    bool IsGenerating { get; }
    /// <summary>True while a generation waits for live dialogue to finish (live lines come first).</summary>
    bool IsWaitingForLive { get; }
    VoiceMessage BuildVoiceMessage(VoiceClipEntity voiceClip);
    Task<VoiceClipGenerationResult> GenerateForVoiceClip(VoiceClipEntity voiceClip, CancellationToken ct = default);
    bool DeleteAudioForVoiceClip(VoiceClipEntity voiceClip);
    bool HasLocalAudio(VoiceClipEntity voiceClip);
    void PlayVoiceClip(VoiceClipEntity voiceClip);
    void StopPlayback();
    string GetAudioPath(VoiceClipEntity voiceClip);
    /// <summary>Generates every clip without local audio; the summary says per reason what did not work.
    /// A stop via <paramref name="ct"/> ends the run with <see cref="BulkGenerationSummary.Stopped"/>, it does not throw.</summary>
    Task<BulkGenerationSummary> GenerateAllUnsaved(IEnumerable<VoiceClipEntity> voiceClips,
        Action<int, int>? onProgress = null, CancellationToken ct = default);
    void DeleteAllSaved(IEnumerable<VoiceClipEntity> voiceClips,
        Action<int, int>? onProgress = null);
    /// <summary>True when the clip's current audio was generated from a game-voice reference (VCM marker, plan §3/§6).</summary>
    bool IsGameVoiceClip(VoiceClipEntity voiceClip);

    /// <summary>
    /// Deletes every clip generated from a game-voice reference — files and generation rows
    /// (feature switched off, plan game-voice-reference §6). Returns the number of rows removed.
    /// </summary>
    int DeleteGameVoiceClips();

    event Action? VoiceClipUpdated;
}
