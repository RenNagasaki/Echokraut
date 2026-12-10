using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

public class OneLineTextTests
{
    [Fact]
    public void Of_SingleLine_Unchanged()
        => Assert.Equal("Hello there", OneLineText.Of("Hello there"));

    [Theory]
    [InlineData("a\nb")]
    [InlineData("a\r\nb")]
    [InlineData("a\rb")]
    [InlineData("a  \n\n  b")]
    public void Of_MoreLinesFollow_FirstLineWithMarker(string text)
        => Assert.Equal("a ...", OneLineText.Of(text));

    [Theory]
    [InlineData("a\n")]
    [InlineData("a\r\n\r\n")]
    [InlineData("a\n   \n\t")]
    public void Of_OnlyBlankLinesFollow_NoMarker(string text)
        => Assert.Equal("a", OneLineText.Of(text));

    [Fact]
    public void Of_TrimsTheEndOfTheFirstLine()
        => Assert.Equal("  a", OneLineText.Of("  a   "));

    [Fact]
    public void Of_EmptyFirstLine_OnlyMarker()
        => Assert.Equal("...", OneLineText.Of("\nb"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Of_NullOrEmpty_Empty(string? text)
        => Assert.Equal("", OneLineText.Of(text));

    [Theory]
    [InlineData("a\nb", true)]
    [InlineData("a\rb", true)]
    [InlineData("a", false)]
    [InlineData("a\n \n", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void IsCut_TrueOnlyWhenTextFollows(string? text, bool expected)
        => Assert.Equal(expected, OneLineText.IsCut(text));
}
