using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

/// <summary>OmniVoice diffusion steps: dropdown entries, status line and the installer gate.</summary>
public class OmniVoiceStepsTextTests
{
    private static string Loc(string key) => "<" + key + ">";

    [Fact]
    public void Options_AreEight_Sixteen_ThirtyTwo_WithTheirLabels_AllSelectable()
    {
        var options = OmniVoiceStepsText.Options(Loc);

        Assert.Equal(
        [
            new PocketOption(8, "<8 - fastest, may drop words on short lines>", true),
            new PocketOption(16, "<16 - recommended>", true),
            new PocketOption(32, "<32 - slowest, marginally better>", true),
        ], options);
    }

    [Fact]
    public void Options_LabelOfAnUnofferedValue_IsTheFirstEntry()
        => Assert.Equal("<8 - fastest, may drop words on short lines>",
            PocketOptionLabels.LabelOf(OmniVoiceStepsText.Options(Loc), 12));

    [Fact]
    public void Status_ActiveEqualsSelected_IsTheRunningText()
        => Assert.Equal("<Running with 16 diffusion steps>",
            OmniVoiceStepsText.Status(16, 16, true, "ELI-1.3.4.0", Loc));

    [Fact]
    public void Status_ActiveDiffers_NamesTheActiveThenTheSelectedValue()
        => Assert.Equal(
            "<Running with 16 diffusion steps - 8 takes effect after the next installer update (comes with a plugin update)>",
            OmniVoiceStepsText.Status(8, 16, true, "ELI-1.3.3.0", Loc));

    [Fact]
    public void Status_UnknownActiveValue_IsEmpty()
        => Assert.Equal(string.Empty, OmniVoiceStepsText.Status(16, null, true, "ELI-1.3.4.0", Loc));

    [Fact]
    public void Status_NotRunning_IsEmpty()
        => Assert.Equal(string.Empty, OmniVoiceStepsText.Status(16, 16, false, "ELI-1.3.4.0", Loc));

    [Theory]
    [InlineData("ELI-1.3.4.0", true)]
    [InlineData("1.3.4.0", true)]
    [InlineData("1.3.5.0", true)]
    [InlineData("ELI-1.4.0.0", true)]
    [InlineData("ELI-1.3.3.0", false)]
    [InlineData("1.3.3.9", false)]
    [InlineData("eli-1.3.3.0", false)]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("garbage", true)]
    public void InstallerPassesSteps_DecidesByVersion_UnknownDoesNotBlock(string? version, bool expected)
        => Assert.Equal(expected, OmniVoiceStepsText.InstallerPassesSteps(version));
}
