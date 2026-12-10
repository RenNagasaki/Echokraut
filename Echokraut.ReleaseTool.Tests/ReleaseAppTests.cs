using Echokraut.ReleaseTool.Commands;
using Echokraut.ReleaseTool.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace Echokraut.ReleaseTool.Tests;

public sealed class ReleaseAppTests
{
    private readonly ToolHarness _tool = new();

    private ICommand Promote() => new PluginmasterPromoteCommand(new FakeTimeProvider(), _tool.Output);

    [Fact]
    public async Task UnknownCommand_ExitsOneWithUsage()
    {
        var exit = await _tool.RunAsync(Promote(), "publish-everything");

        Assert.Equal(1, exit);
        Assert.Equal($"error: unknown command 'publish-everything'; {Cli.ArgumentParser.Usage}\n", _tool.Stderr);
        Assert.Equal("", _tool.Stdout);
    }

    [Fact]
    public async Task UnknownOption_ExitsOneBeforeTheCommandRuns()
    {
        var exit = await _tool.RunAsync(Promote(), "pluginmaster-promote", "--pluginmaster", "missing.json", "--force", "yes");

        Assert.Equal(1, exit);
        Assert.Equal("error: pluginmaster-promote: unknown option --force\n", _tool.Stderr);
    }

    [Fact]
    public async Task CommandFailure_IsOneErrorLine()
    {
        var exit = await _tool.RunAsync(Promote(),
            "pluginmaster-promote", "--pluginmaster", "/nonexistent/pluginmaster.json", "--rollout-dir", "/nonexistent", "--min-age-days", "3");

        Assert.Equal(1, exit);
        Assert.Equal("error: pluginmaster /nonexistent/pluginmaster.json does not exist\n", _tool.Stderr);
    }
}
