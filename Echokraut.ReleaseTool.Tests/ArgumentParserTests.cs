using Echokraut.ReleaseTool.Cli;

namespace Echokraut.ReleaseTool.Tests;

public sealed class ArgumentParserTests
{
    [Fact]
    public void Parse_ReadsCommandOptionsAndFlags()
    {
        var parsed = ArgumentParser.Parse(["pluginmaster-beta", "--tag", "0.20.1.0", "--dry-run", "--plugin", "Echokraut"]);

        Assert.Equal("pluginmaster-beta", parsed.Command);
        Assert.Equal("0.20.1.0", parsed.Required("tag"));
        Assert.Equal("Echokraut", parsed.Optional("plugin"));
        Assert.Null(parsed.Optional("zip"));
        Assert.True(parsed.HasFlag("dry-run"));
        Assert.False(parsed.HasFlag("print-download-url"));
    }

    [Theory]
    [InlineData(new string[0], ArgumentParser.Usage)]
    [InlineData(new[] { "--tag" }, ArgumentParser.Usage)]
    [InlineData(new[] { "check-inputs", "--tag" }, "check-inputs: option --tag needs a value")]
    [InlineData(new[] { "check-inputs", "--tag", "--zip", "x" }, "check-inputs: option --tag needs a value")]
    [InlineData(new[] { "check-inputs", "--tag", "1", "--tag", "2" }, "check-inputs: --tag given twice")]
    [InlineData(new[] { "check-inputs", "stray" }, "check-inputs: unexpected argument 'stray'")]
    [InlineData(new[] { "check-inputs", "--dry-run", "--dry-run" }, "check-inputs: --dry-run given twice")]
    public void Parse_RefusesMalformedArguments(string[] args, string error)
    {
        var e = Assert.Throws<ReleaseToolException>(() => ArgumentParser.Parse(args));

        Assert.Equal(error, e.Message);
    }

    [Fact]
    public void Required_NamesTheMissingOption()
    {
        var parsed = ArgumentParser.Parse(["github-release"]);

        var e = Assert.Throws<ReleaseToolException>(() => parsed.Required("about"));

        Assert.Equal("github-release: option --about is required", e.Message);
    }

    [Fact]
    public void EnsureOnly_RefusesOptionsTheCommandDoesNotKnow()
    {
        var parsed = ArgumentParser.Parse(["pluginmaster-promote", "--min-age-days", "3", "--dry-run"]);

        var e = Assert.Throws<ReleaseToolException>(() => parsed.EnsureOnly(["pluginmaster", "rollout-dir", "min-age-days"]));

        Assert.Equal("pluginmaster-promote: unknown option --dry-run", e.Message);
    }
}
