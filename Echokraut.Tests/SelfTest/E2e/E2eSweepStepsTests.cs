using System.Collections.Generic;
using Echokraut.Services;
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

    // The windows register these names as literals (config Logs tab, VC detail window).
    [Theory]
    [InlineData("logs", "text:logs:open-first")]
    [InlineData("clips", "text:clips:open-first")]
    public void TextOpenFirstStep_IsTheNameTheWindowsRegister(string list, string step)
    {
        Assert.Equal(step, E2eSweepSteps.TextOpenFirstStep(list));
        Assert.StartsWith(E2eSweepSteps.TextStepPrefix, step);
    }

    [Fact]
    public void Run_UnknownControl_ReturnsFalse()
    {
        Assert.False(new E2eSweepSteps().Run(E2eSweepSteps.PickStep("quest-type", 0)));
    }

    private sealed class FakeListView : IListScrollView
    {
        public int Total { get; set; }
        public int FirstVisible { get; set; }
        public int VisibleRows { get; set; }
        public readonly List<int> ScrolledTo = [];
        public void ScrollTo(int firstRow) => ScrolledTo.Add(firstRow);
    }

    [Fact]
    public void List_RegistersAListControlReadFromTheView()
    {
        var view = new FakeListView { Total = 150, FirstVisible = 12, VisibleRows = 10 };
        var steps = new E2eSweepSteps().List("voices", view);
        view.FirstVisible = 140;

        var control = Assert.Single(steps.Controls);

        Assert.Equal(new OwnedWindowControl("voices", OwnedWindowControlKind.List, control.Options, null, 140, 150, 10), control);
        Assert.Empty(control.Options);
    }

    [Fact]
    public void List_EndAndStartSteps_ScrollToTheEndAndToRowZero()
    {
        var view = new FakeListView { Total = 150, VisibleRows = 10 };
        var steps = new E2eSweepSteps().List("voices", view);

        Assert.True(steps.Run("list:voices:end"));
        Assert.True(steps.Run("list:voices:start"));

        Assert.Equal([int.MaxValue, 0], view.ScrolledTo);
        Assert.Equal(["list:voices:end", "list:voices:start"], steps.Names);
    }

    [Fact]
    public void List_IsNoPickOrSlideTarget()
    {
        var view = new FakeListView { Total = 150, VisibleRows = 10 };
        var steps = new E2eSweepSteps().List("voices", view);

        Assert.False(steps.Run(E2eSweepSteps.PickStep("voices", 0)));
        Assert.False(steps.Run(E2eSweepSteps.SlideStep("voices", 5)));
        Assert.False(steps.Run(E2eSweepSteps.TypeStep("voices", "x")));
        Assert.Empty(view.ScrolledTo);
    }

    [Fact]
    public void List_NoView_RegistersNothing()
    {
        var steps = new E2eSweepSteps().List("voices", null);

        Assert.Empty(steps.Controls);
        Assert.Empty(steps.Names);
    }
}
