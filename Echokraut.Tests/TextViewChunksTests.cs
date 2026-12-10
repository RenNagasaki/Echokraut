using System;
using System.Linq;
using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

public class TextViewChunksTests
{
    [Fact]
    public void Split_KeepsLineBreaksAsChunks()
        => Assert.Equal(new[] { "one", "two", "three", "four" }, TextViewChunks.Split("one\ntwo\r\nthree\rfour", 400));

    [Fact]
    public void Split_KeepsEmptyLines()
        => Assert.Equal(new[] { "a", "", "b" }, TextViewChunks.Split("a\n\nb", 400));

    [Fact]
    public void Split_NoSpaces_HardCutAtTheLimit()
    {
        var chunks = TextViewChunks.Split(new string('x', 900), 400);

        Assert.Equal(new[] { 400, 400, 100 }, chunks.Select(c => c.Length));
    }

    [Fact]
    public void Split_LongLine_CutsAtTheLastSpaceBeforeTheLimit()
    {
        var first = new string('a', 390) + " bbbb";
        var text = first + " " + new string('c', 20);

        var chunks = TextViewChunks.Split(text, 400);

        Assert.Equal(new[] { first, new string('c', 20) }, chunks);
    }

    [Fact]
    public void Split_SpaceRightAtTheLimit_FullChunk()
    {
        var text = new string('a', 400) + " " + "b";

        Assert.Equal(new[] { new string('a', 400), "b" }, TextViewChunks.Split(text, 400));
    }

    [Fact]
    public void Split_SurrogatePairAtTheLimit_StaysWhole()
    {
        const string emoji = "\U0001F600";
        var text = new string('x', 399) + emoji + "yy";

        var chunks = TextViewChunks.Split(text, 400);

        Assert.Equal(new[] { new string('x', 399), emoji + "yy" }, chunks);
    }

    [Fact]
    public void Split_ShortLine_Unchanged()
        => Assert.Equal(new[] { "short line" }, TextViewChunks.Split("short line", 400));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Split_NullOrEmpty_OneEmptyChunk(string? text)
        => Assert.Equal(new[] { "" }, TextViewChunks.Split(text, 400));

    [Fact]
    public void Split_MaxCharsBelowOne_Throws()
        => Assert.Throws<ArgumentOutOfRangeException>(() => TextViewChunks.Split("abc", 0));
}
