using Echokraut.Windows.E2eUi;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

public class E2eSweepStepsTests
{
    [Theory]
    [InlineData("pick:quest-type:3", "quest-type", "3")]
    [InlineData("pick:logs/dialogue:0", "logs/dialogue", "0")]
    [InlineData("slide:global-volume=150", "global-volume", "150")]
    [InlineData("slide:dialogue-3d=-1", "dialogue-3d", "-1")]
    [InlineData("type:voice-search=a=b", "voice-search", "a=b")]
    [InlineData("type:search=", "search", "")]
    public void ParseControlStep_SplitsNameAndArgument(string step, string name, string arg)
    {
        Assert.Equal((name, arg), E2eSweepSteps.ParseControlStep(step));
    }

    [Theory]
    [InlineData("tab:voices")]
    [InlineData("pick:noindex")]
    [InlineData("slide:novalue")]
    [InlineData("dropdown:engine:open")]
    public void ParseControlStep_NoControlStep_IsNull(string step)
    {
        Assert.Equal((null, null), E2eSweepSteps.ParseControlStep(step));
    }

    [Fact]
    public void StepNames_RoundTripThroughTheParser()
    {
        Assert.Equal(("quest-type", "7"), E2eSweepSteps.ParseControlStep(E2eSweepSteps.PickStep("quest-type", 7)));
        Assert.Equal(("chat-3d", "42"), E2eSweepSteps.ParseControlStep(E2eSweepSteps.SlideStep("chat-3d", 42)));
        Assert.Equal(("search", "Echokraut Selftest 01"), E2eSweepSteps.ParseControlStep(E2eSweepSteps.TypeStep("search", "Echokraut Selftest 01")));
    }

    [Fact]
    public void Run_UnknownControl_ReturnsFalse()
    {
        Assert.False(new E2eSweepSteps().Run(E2eSweepSteps.PickStep("quest-type", 0)));
    }
}
