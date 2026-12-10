using System.Threading;
using System.Threading.Tasks;
using Echokraut.Services.Queue;
using Echokraut.Services.SelfTest.Checks;
using Echokraut.Services.SelfTest.E2e.Scenarios;
using Echotools.Logging.Enums;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// Production side of <see cref="E2eFpsPart"/>'s <c>speak</c> seam: one dialog sentence through the self-test speech
/// path (as the pipeline check), waited until played. Clip row and throwaway speaker are recorded in
/// <c>createdIds</c> first and removed again, so a reload mid-line leaves nothing behind.
/// </summary>
public sealed class E2eDialogSpeaker
{
    private readonly E2eSelfTestSpeaker _speaker;
    private readonly IVoiceMessageQueue _queue;
    private readonly IAudioPlaybackService _playback;
    private readonly IDatabaseService _db;

    public E2eDialogSpeaker(E2eSelfTestSpeaker speaker, IVoiceMessageQueue queue, IAudioPlaybackService playback, IDatabaseService db)
    {
        _speaker = speaker;
        _queue = queue;
        _playback = playback;
        _db = db;
    }

    /// <summary>Null when the sentence played, else why not.</summary>
    public async Task<string?> SpeakAsync(E2eContext ctx, string text, CancellationToken ct)
    {
        SelfTestSpeech? speech = null;
        var clipId = 0;
        try
        {
            ctx.State.CreatedIds.Add(Stages.CleanupStage.CharacterPrefix + PipelineCheck.SpeakerName);
            ctx.Save();
            speech = await _speaker.SendAsync(TextSource.VoiceTest, text).ConfigureAwait(false);
            if (speech.Queued is not { } message) return $"not queued: {speech.WhyNotQueued()}";
            clipId = message.VoiceClipId;
            if (clipId > 0) ctx.State.CreatedIds.Add(Stages.CleanupStage.ClipPrefix + clipId);
            ctx.Save();
            var entry = await PlaybackWatch.WaitForEntryAsync(_queue, e => ReferenceEquals(e.Message, message), ct).ConfigureAwait(false);
            return await PlaybackWatch.WaitPlayedAsync(_queue, entry, "fps dialog line", ct).ConfigureAwait(false);
        }
        finally
        {
            if (speech?.Queued is { } queued && ct.IsCancellationRequested) _playback.StopPlaying(queued);
            if (clipId > 0 && ctx.State.CreatedIds.Remove(Stages.CleanupStage.ClipPrefix + clipId)) _db.DeleteVoiceClip(clipId);
            _speaker.RemoveTraces(speech);
            ctx.State.CreatedIds.Remove(Stages.CleanupStage.CharacterPrefix + PipelineCheck.SpeakerName);
            ctx.Save();
        }
    }
}
