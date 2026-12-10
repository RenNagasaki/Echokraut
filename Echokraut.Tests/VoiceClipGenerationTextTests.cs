using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

public class VoiceClipGenerationTextTests
{
    [Fact]
    public void AllKeys_AreTranslated() => LocAssert.Translated(VoiceClipGenerationText.Keys);

    [Fact]
    public void Summary_NamesSpeakersWithoutVoice_NarratorForEmptyName_EllipsisBeyondThree()
    {
        var summary = new BulkGenerationSummary { Total = 7 };
        summary.Record(VoiceClipGenerationResult.Generated, "Y'shtola");
        summary.Record(VoiceClipGenerationResult.NoVoice, "Thancred");
        summary.Record(VoiceClipGenerationResult.NoVoice, "Thancred");
        summary.Record(VoiceClipGenerationResult.NoVoice, "");
        summary.Record(VoiceClipGenerationResult.NoVoice, "Urianger");
        summary.Record(VoiceClipGenerationResult.NoVoice, "Alisaie");
        summary.Record(VoiceClipGenerationResult.BackendFailed, "Alphinaud");

        Assert.Equal("1 generated · 5 without a voice (Thancred, Narrator, Urianger, …) · 1 failed",
            VoiceClipGenerationText.Summary(summary));
    }

    [Fact]
    public void Summary_Stopped_IsPrefixed_AndLoginCountShown()
    {
        var summary = new BulkGenerationSummary { Total = 3, Stopped = true };
        summary.Record(VoiceClipGenerationResult.UnresolvedPlayerName, "Tataru");

        Assert.Equal("Stopped: 0 generated · 1 need a logged-in character", VoiceClipGenerationText.Summary(summary));
    }

    [Fact]
    public void Summary_BackendUnreachable_SaysNothingWasGenerated()
    {
        Assert.Equal("Backend not reachable — nothing generated.",
            VoiceClipGenerationText.Summary(new BulkGenerationSummary { BackendUnreachable = true }));
    }

    [Theory]
    [InlineData(VoiceClipGenerationResult.Generated, null)]
    [InlineData(VoiceClipGenerationResult.NoVoice, "No voice for Thancred: assign one with Edit Character.")]
    [InlineData(VoiceClipGenerationResult.UnresolvedPlayerName, "Log in with a character first.")]
    [InlineData(VoiceClipGenerationResult.Disabled, "Live generation is off (Backend tab).")]
    [InlineData(VoiceClipGenerationResult.BackendFailed, "Generation failed, see /xllog.")]
    [InlineData(VoiceClipGenerationResult.Preempted, "Generation failed, see /xllog.")]
    public void Single_TellsTheReason(VoiceClipGenerationResult result, string? expected)
    {
        Assert.Equal(expected, VoiceClipGenerationText.Single(result, "Thancred"));
    }
}
