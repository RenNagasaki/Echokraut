using Echokraut.Services;
using Xunit;

namespace Echokraut.Tests;

public class OwnedWindowsProbeTests
{
    [Fact]
    public void NodeRect_ScalesSizeButNotTheScreenPosition()
    {
        var rect = ProbeGeometry.NodeRect(100, 50, 200, 20, 1.5f);

        Assert.Equal(new ProbeRect(100, 50, 300, 30), rect);
        Assert.Equal(400, rect.Right);
        Assert.Equal(80, rect.Bottom);
    }

    [Fact]
    public void Intersect_NoClipYet_TakesTheNextRect()
    {
        Assert.Equal(new ProbeRect(10, 10, 100, 100), ProbeGeometry.Intersect(null, new ProbeRect(10, 10, 100, 100)));
    }

    [Fact]
    public void Intersect_NestedClips_KeepOnlyTheSharedArea()
    {
        var outer = new ProbeRect(0, 0, 300, 200);
        var inner = new ProbeRect(100, 150, 300, 100);

        Assert.Equal(new ProbeRect(100, 150, 200, 50), ProbeGeometry.Intersect(outer, inner));
    }

    [Fact]
    public void Intersect_DisjointClips_GiveAnEmptyArea()
    {
        var clip = ProbeGeometry.Intersect(new ProbeRect(0, 0, 50, 50), new ProbeRect(100, 100, 10, 10))!.Value;

        Assert.Equal(0, clip.Width);
        Assert.Equal(0, clip.Height);
        Assert.False(ProbeGeometry.Inside(new ProbeRect(100, 100, 5, 5), clip));
    }

    [Theory]
    [InlineData(10, 10, 80, 80, true)]     // well inside
    [InlineData(0, 0, 100, 100, true)]     // exactly the clip
    [InlineData(-0.5f, 0, 100.5f, 100, true)] // within the 1 px slack
    [InlineData(10, 95, 50, 20, false)]    // reaches out at the bottom (scrolled below the panel)
    [InlineData(10, -20, 50, 15, false)]   // above the panel (scrolled out at the top)
    public void Inside_JudgesAgainstTheClipWithOnePixelSlack(float x, float y, float w, float h, bool inside)
    {
        Assert.Equal(inside, ProbeGeometry.Inside(new ProbeRect(x, y, w, h), new ProbeRect(0, 0, 100, 100)));
    }

    [Fact]
    public void Inside_WithoutClip_IsAlwaysInside()
    {
        Assert.True(ProbeGeometry.Inside(new ProbeRect(-500, -500, 10, 10), null));
    }

    [Theory]
    [InlineData(0, 0, 50, 20, 40, 10, 50, 20, true)]   // shares 10x10
    [InlineData(0, 0, 50, 20, 0, 20, 50, 20, false)]   // touching rows
    [InlineData(0, 0, 50, 20, 0, 19.5f, 50, 20, false)] // within the slack
    [InlineData(0, 0, 50, 20, 49.5f, 0, 50, 20, false)] // side by side within the slack
    public void Overlap_NeedsMoreThanTheSlackOnBothAxes(float ax, float ay, float aw, float ah, float bx, float by, float bw, float bh, bool overlap)
    {
        Assert.Equal(overlap, ProbeGeometry.Overlap(new ProbeRect(ax, ay, aw, ah), new ProbeRect(bx, by, bw, bh)));
    }

    [Fact]
    public void Text_CutVertically_OnlyForWrappingTextTallerThanItsNode()
    {
        Assert.True(new OwnedWindowText("two lines", 200, 150, Wraps: true, NodeHeight: 20, DrawHeight: 40).CutVertically);
        Assert.False(new OwnedWindowText("fits", 200, 150, Wraps: true, NodeHeight: 40, DrawHeight: 40.5f).CutVertically);
        Assert.False(new OwnedWindowText("single line", 200, 150, Wraps: false, NodeHeight: 20, DrawHeight: 40).CutVertically);
        Assert.False(new OwnedWindowText("no height read", 200, 150, Wraps: true, NodeHeight: 0, DrawHeight: 40).CutVertically);
    }

    [Fact]
    public void Text_Rect_TakesTheLargerOfNodeAndDrawnSize()
    {
        var text = new OwnedWindowText("t", 100, 140, false, 10, 20, NodeHeight: 30, DrawHeight: 15);

        Assert.Equal(new ProbeRect(10, 20, 140, 30), text.Rect);
    }

    [Fact]
    public void Text_AtScaleOne_RowsApart_AtScaleOneAndAHalf_TheyOverlap()
    {
        // Rows 24 px apart on the screen, 20 px high nodes: 30 px once the window is scaled by 1.5.
        var clip = new ProbeRect(0, 0, 1000, 1000);
        var a1 = ProbeGeometry.Text("a", 10, 100, 200, 20, 80, 14, false, 1f, clip);
        var b1 = ProbeGeometry.Text("b", 10, 124, 200, 20, 80, 14, false, 1f, clip);
        var a15 = ProbeGeometry.Text("a", 10, 100, 200, 20, 80, 14, false, 1.5f, clip);
        var b15 = ProbeGeometry.Text("b", 10, 124, 200, 20, 80, 14, false, 1.5f, clip);

        Assert.False(ProbeGeometry.Overlap(a1.Rect, b1.Rect));
        Assert.True(ProbeGeometry.Overlap(a15.Rect, b15.Rect));
        Assert.Equal(new ProbeRect(10, 100, 300, 30), a15.Rect);
        Assert.Equal(120, a15.DrawWidth);
        Assert.Equal(21, a15.DrawHeight);
    }

    [Fact]
    public void Text_ScaledPastTheClip_IsNotInClip()
    {
        var clip = new ProbeRect(0, 0, 400, 125);

        Assert.True(ProbeGeometry.Text("t", 10, 100, 200, 20, 80, 14, false, 1f, clip).InClip);
        Assert.False(ProbeGeometry.Text("t", 10, 100, 200, 20, 80, 14, false, 1.5f, clip).InClip);
    }
}
