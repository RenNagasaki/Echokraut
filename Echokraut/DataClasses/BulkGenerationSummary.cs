using System.Collections.Generic;
using Echokraut.Enums;

namespace Echokraut.DataClasses;

/// <summary>Outcome of a "Generate All Unsaved" run, counted per reason so the window can say what went wrong.</summary>
public sealed class BulkGenerationSummary
{
    private readonly List<string> _speakersWithoutVoice = new();

    public int Total { get; init; }
    public int Generated { get; private set; }
    public int NoVoice { get; private set; }
    public int UnresolvedPlayerName { get; private set; }
    public int Failed { get; private set; }
    public bool BackendUnreachable { get; init; }
    public bool Stopped { get; set; }

    /// <summary>Distinct speaker names of the clips that had no voice, in the order met.</summary>
    public IReadOnlyList<string> SpeakersWithoutVoice => _speakersWithoutVoice;

    public void Record(VoiceClipGenerationResult result, string speakerName)
    {
        switch (result)
        {
            case VoiceClipGenerationResult.Generated:
                Generated++;
                break;
            case VoiceClipGenerationResult.NoVoice:
                NoVoice++;
                if (!_speakersWithoutVoice.Contains(speakerName))
                    _speakersWithoutVoice.Add(speakerName);
                break;
            case VoiceClipGenerationResult.UnresolvedPlayerName:
                UnresolvedPlayerName++;
                break;
            default:
                Failed++;
                break;
        }
    }
}
