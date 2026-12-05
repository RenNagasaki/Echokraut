using Echokraut.DataClasses;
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
        Assert.Equal("omnivoice|False|True", NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", false, true));
        Assert.Equal("omnivoice|True|True", NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", true, true));
    }

    [Fact]
    public void LayoutKey_ChangesWhenTheVersionLineAppearsOrVanishes()
        => Assert.NotEqual(
            NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", true, false),
            NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", true, true));

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void VersionRowShown_FollowsTheLocalInstall(bool localInstall, bool expected)
    {
        var config = new Configuration();
        config.EchokrauTts.LocalInstall = localInstall;
        Assert.Equal(expected, NativeEchokrauTtsBuilder.LocalInstanceNodes.VersionRowShown(config));
    }

    [Fact]
    public void LayoutKey_ChangesWithTheEngine()
        => Assert.NotEqual(
            NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("pocket", false, true),
            NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", false, true));

    // Frame order in both windows: IsShownFor (BeginFrame) -> Update (Stage) -> LayoutKey (Applied).
    [Fact]
    public void FrameLatch_StatusStagedInFrameN_IsVisibleAndKeyedTogetherInFrameNPlus1()
    {
        var latch = new NativeEchokrauTtsBuilder.FrameLatch();

        var visibleN = latch.BeginFrame();
        latch.Stage(true);
        var keyN = NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", latch.Applied, true);

        var visibleN1 = latch.BeginFrame();
        latch.Stage(true);
        var keyN1 = NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", latch.Applied, true);

        Assert.False(visibleN);
        Assert.Equal("omnivoice|False|True", keyN);
        Assert.True(visibleN1);
        Assert.Equal("omnivoice|True|True", keyN1);
    }

    [Fact]
    public void FrameLatch_StatusClearedInFrameN_HidesAndRekeysTogetherInFrameNPlus1()
    {
        var latch = new NativeEchokrauTtsBuilder.FrameLatch();
        latch.Stage(true);
        latch.BeginFrame();

        var visibleN = latch.BeginFrame();
        latch.Stage(false);
        var keyN = NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", latch.Applied, true);

        var visibleN1 = latch.BeginFrame();
        var keyN1 = NativeEchokrauTtsBuilder.LocalInstanceNodes.ComposeLayoutKey("omnivoice", latch.Applied, true);

        Assert.True(visibleN);
        Assert.Equal("omnivoice|True|True", keyN);
        Assert.False(visibleN1);
        Assert.Equal("omnivoice|False|True", keyN1);
    }
}
