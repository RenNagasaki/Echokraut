using Echokraut.ReleaseTool.Changelog;

namespace Echokraut.ReleaseTool.Tests;

public sealed class ChangelogMarkdownConverterTests
{
    private const char ByteOrderMark = (char)0xFEFF;

    private const string Sample =
        "================\n" +
        "ECHOKRAUT CHANGELOG\n" +
        "v1.2.3.4\n" +
        "================\n" +
        "\n" +
        "================\n" +
        "MAJOR NEW FEATURES\n" +
        "================\n" +
        "\n" +
        "[NEW] Shiny thing\n" +
        "  First line of the\n" +
        "  description.\n" +
        "\n" +
        "  - A sub bullet that\n" +
        "    continues here\n" +
        "\n" +
        "[Voices] Plain title\n" +
        "  Its paragraph.\n" +
        "\n" +
        "================\n" +
        "BUG FIXES\n" +
        "================\n" +
        "\n" +
        "- Fixed a crash\n" +
        "- Fixed another\n" +
        "\n" +
        "================\n" +
        "EMPTY SECTION\n" +
        "================\n" +
        "\n";

    [Fact]
    public void Convert_DropsHeaderMakesHeadingsAndKeepsBullets()
    {
        var markdown = ChangelogMarkdownConverter.Convert(Sample);

        Assert.Equal(
            "## MAJOR NEW FEATURES\n\n" +
            "**Shiny thing**\n" +
            "First line of the description.\n" +
            "\n" +
            "- A sub bullet that continues here\n" +
            "\n" +
            "[Voices] Plain title\n" +
            "Its paragraph.\n" +
            "\n" +
            "## BUG FIXES\n\n" +
            "- Fixed a crash\n" +
            "- Fixed another",
            markdown);
    }

    [Fact]
    public void Convert_IgnoresByteOrderMarkAndCrlf()
    {
        var withBom = ByteOrderMark + Sample.Replace("\n", "\r\n");

        Assert.Equal(ChangelogMarkdownConverter.Convert(Sample), ChangelogMarkdownConverter.Convert(withBom));
    }

    [Fact]
    public void Convert_DropsReleaseTagHeaderVariant()
    {
        var text = "====\nVom Release-Tag 1.0.0.0\n====\n\n====\nVERBESSERUNGEN\n====\n\n- Schneller\n";

        Assert.Equal("## VERBESSERUNGEN\n\n- Schneller", ChangelogMarkdownConverter.Convert(text));
    }

    [Theory]
    [InlineData("", false, true)]
    [InlineData(" \n\t\r\n", false, true)]
    [InlineData("\n", true, true)]
    [InlineData("x", true, false)]
    public void IsBlank_TreatsWhitespaceAndByteOrderMarkAsBlank(string text, bool withBom, bool blank)
    {
        Assert.Equal(blank, ChangelogMarkdownConverter.IsBlank(withBom ? ByteOrderMark + text : text));
    }
}
