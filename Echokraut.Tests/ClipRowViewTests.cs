using Echokraut.Helper.Functional;
using KamiToolKit.Core.Enums;
using Xunit;

namespace Echokraut.Tests;

public class ClipRowViewTests
{
    [Theory]
    [InlineData(false, false, "Hello -PlayerFirstName-")]
    [InlineData(false, true, "Hello -PlayerFirstName-")]
    [InlineData(true, false, "Hello -PlayerFirstName-")]
    [InlineData(true, true, "[Game voice] Hello -PlayerFirstName-")]
    public void Text_MarksOnlySavedGameVoiceClips(bool hasAudio, bool isGameVoice, string expected)
        => Assert.Equal(expected, ClipRowView.Text("Hello -PlayerFirstName-", hasAudio, isGameVoice, "Game voice"));

    [Fact]
    public void Buttons_NoAudioNotPlaying_GenerateAndPlay()
        => Assert.Equal(
            (CircleButtonIcon.Volume, CircleButtonIcon.MusicNote, "Generate and play voice clip", "Generate"),
            ClipRowView.Buttons(hasAudio: false, isPlaying: false));

    [Fact]
    public void Buttons_AudioNotPlaying_PlayAndGenerateAgain()
        => Assert.Equal(
            (CircleButtonIcon.Volume, CircleButtonIcon.Refresh, "Play voice clip", "Generate again"),
            ClipRowView.Buttons(hasAudio: true, isPlaying: false));

    [Fact]
    public void Buttons_AudioPlaying_Stop()
        => Assert.Equal(
            (CircleButtonIcon.Mute, CircleButtonIcon.Refresh, "Stop voice clip", "Generate again"),
            ClipRowView.Buttons(hasAudio: true, isPlaying: true));

    [Fact]
    public void Buttons_GeneratingForPlayback_StopWhileAudioMissing()
        => Assert.Equal(
            (CircleButtonIcon.Mute, CircleButtonIcon.MusicNote, "Stop voice clip", "Generate"),
            ClipRowView.Buttons(hasAudio: false, isPlaying: true));

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void CanGenerate_NeedsLiveBackendAndNoBatch(bool liveGeneration, bool isGenerating, bool expected)
        => Assert.Equal(expected, ClipRowView.CanGenerate(liveGeneration, isGenerating));

    [Theory]
    [InlineData(true, false, false, false, true)]
    [InlineData(false, true, false, true, true)]
    [InlineData(false, false, true, false, true)]
    [InlineData(false, false, false, false, false)]
    [InlineData(false, false, true, true, false)]
    public void CanPlay_SavedPlayingOrGeneratable(bool hasAudio, bool isPlaying, bool liveGeneration, bool isGenerating, bool expected)
        => Assert.Equal(expected, ClipRowView.CanPlay(hasAudio, isPlaying, liveGeneration, isGenerating));
}
