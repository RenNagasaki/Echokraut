using Echokraut.Windows.Native;
using Xunit;

namespace Echokraut.Tests;

public class NativeEchokrauTtsBuilderTests
{
    [Fact]
    public void StatusLine_ShowsWhyTheLaunchEnded()
        => Assert.Equal("EchokrauTTS stopped: no model",
            NativeEchokrauTtsBuilder.LocalInstanceNodes.StatusLine(true, "bad path", "EchokrauTTS stopped: no model"));

    [Fact]
    public void StatusLine_BadPathComesFirst()
        => Assert.Equal("bad path",
            NativeEchokrauTtsBuilder.LocalInstanceNodes.StatusLine(false, "bad path", "EchokrauTTS stopped: no model"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void StatusLine_NothingToSay_IsHidden(string? launchFailure)
        => Assert.Null(NativeEchokrauTtsBuilder.LocalInstanceNodes.StatusLine(true, "bad path", launchFailure));

    [Theory]
    [InlineData("Running with 16 diffusion steps", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OmniVoiceStatusShown_OnlyForANonEmptyText(string? status, bool expected)
        => Assert.Equal(expected, NativeEchokrauTtsBuilder.LocalInstanceNodes.StatusShown(status!));

    [Fact]
    public void LayoutKey_ChangesWhenTheStatusAppearsOrVanishes()
    {
        Assert.Equal("omnivoice|False", NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", false));
        Assert.Equal("omnivoice|True", NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", true));
    }

    [Fact]
    public void LayoutKey_ChangesWithTheEngine()
        => Assert.NotEqual(
            NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("pocket", false),
            NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", false));

    // Frame order in both windows: IsShownFor (BeginFrame) -> Update (Stage) -> LayoutKey (Applied).
    [Fact]
    public void FrameLatch_StatusStagedInFrameN_IsVisibleAndKeyedTogetherInFrameNPlus1()
    {
        var latch = new NativeEchokrauTtsBuilder.FrameLatch();

        var visibleN = latch.BeginFrame();
        latch.Stage(true);
        var keyN = NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", latch.Applied);

        var visibleN1 = latch.BeginFrame();
        latch.Stage(true);
        var keyN1 = NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", latch.Applied);

        Assert.False(visibleN);
        Assert.Equal("omnivoice|False", keyN);
        Assert.True(visibleN1);
        Assert.Equal("omnivoice|True", keyN1);
    }

    [Fact]
    public void FrameLatch_StatusClearedInFrameN_HidesAndRekeysTogetherInFrameNPlus1()
    {
        var latch = new NativeEchokrauTtsBuilder.FrameLatch();
        latch.Stage(true);
        latch.BeginFrame();

        var visibleN = latch.BeginFrame();
        latch.Stage(false);
        var keyN = NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", latch.Applied);

        var visibleN1 = latch.BeginFrame();
        var keyN1 = NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", latch.Applied);

        Assert.True(visibleN);
        Assert.Equal("omnivoice|True", keyN);
        Assert.False(visibleN1);
        Assert.Equal("omnivoice|False", keyN1);
    }
}
