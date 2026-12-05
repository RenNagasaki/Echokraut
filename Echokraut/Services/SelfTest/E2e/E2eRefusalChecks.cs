using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// The judgements of the E2E part <c>refusal:omnivoice-no-transcript</c> (release test plan R2b), kept apart from the
/// game: a voice sample without transcript is transcribed by the wrapper (ASR fallback on, its default) or refused with
/// 422 (fallback off), and the plugin logs the refusal as a Warning, never as an Error.
/// </summary>
public static class E2eRefusalChecks
{
    /// <summary>The wrapper's switch for transcribing a reference sample that has no transcript.</summary>
    public const string AsrKey = "asr_for_missing_ref_text";

    /// <summary>
    /// One generation with the transcript-less sample. <paramref name="expectRefusal"/> false: audio came back and the
    /// wrapper wrote the transcript next to the sample. True: no audio, at least one Warning naming the 422 refusal among
    /// the generation's own log <paramref name="entries"/>, and no Error. Null when it holds.
    /// </summary>
    public static string? Judge(long bytes, bool transcriptWritten, IReadOnlyList<LogMessage> entries, bool expectRefusal)
    {
        var problems = new List<string>();
        var errors = entries.Where(e => e.Type == LogType.Error).ToList();
        if (expectRefusal)
        {
            if (bytes > 0) problems.Add($"audio came back ({bytes} bytes) although the sample has no transcript");
            if (!entries.Any(e => e.Type == LogType.Warning && e.Message.Contains("refused: 422", StringComparison.Ordinal)))
            {
                var refusal = entries.FirstOrDefault(e => e.Message.Contains("refused", StringComparison.Ordinal));
                problems.Add(refusal == null
                    ? "no Warning 'refused: 422' in the generation's log"
                    : $"refusal logged as {refusal.Type}: '{refusal.Message}'");
            }
        }
        else
        {
            if (bytes <= 0) problems.Add("no audio although the wrapper transcribes a sample without transcript by default");
            if (!transcriptWritten) problems.Add("the wrapper wrote no transcript next to the sample");
        }
        if (errors.Count > 0) problems.Add($"{errors.Count} Error entr{(errors.Count == 1 ? "y" : "ies")}: '{errors[0].Message}'");
        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    /// <summary>
    /// The wrapper config with <see cref="AsrKey"/> set to <paramref name="enabled"/>, every other value kept. Throws on
    /// text that is not a JSON object (the caller must not write a config the wrapper cannot read).
    /// </summary>
    public static string WithAsr(string configJson, bool enabled)
    {
        var root = JsonNode.Parse(configJson) as JsonObject
                   ?? throw new FormatException("the wrapper config is not a JSON object");
        root[AsrKey] = enabled;
        return root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>UTF-8 without BOM: the wrapper reads its config with <c>json.loads</c>, which refuses a BOM.</summary>
    public static readonly Encoding ConfigEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// The reference sample to copy: the first top-level WAV (by name) of <paramref name="samplesDir"/> that has a
    /// non-empty transcript next to it, never one of the run's own copies (<paramref name="ownPrefix"/>). Null when none.
    /// </summary>
    public static string? SourceSample(string samplesDir, string ownPrefix)
    {
        if (!Directory.Exists(samplesDir)) return null;
        return Directory.EnumerateFiles(samplesDir, "*.wav", SearchOption.TopDirectoryOnly)
            .Where(f => !Path.GetFileName(f).StartsWith(ownPrefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(f => TranscriptOf(f) is var txt && File.Exists(txt) && new FileInfo(txt).Length > 0);
    }

    /// <summary>The transcript sidecar of a sample: the same name with <c>.txt</c>.</summary>
    public static string TranscriptOf(string wav) => Path.ChangeExtension(wav, ".txt");
}
