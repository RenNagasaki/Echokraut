using Echokraut.ReleaseTool.Commands;
using Echokraut.ReleaseTool.GitHub;
using Echokraut.ReleaseTool.Output;

namespace Echokraut.ReleaseTool;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var timeProvider = TimeProvider.System;
        var output = new ToolOutput(Console.Out, Console.Error);
        using var handler = new SocketsHttpHandler();
        var clientFactory = new GitHubReleaseClientFactory(handler, Environment.GetEnvironmentVariable, timeProvider);
        var app = new ReleaseApp(
        [
            new CheckInputsCommand(output),
            new GitHubReleaseCommand(clientFactory, output),
            new PluginmasterBetaCommand(timeProvider, output),
            new PluginmasterPromoteCommand(timeProvider, output),
        ], output);
        return await app.RunAsync(args, CancellationToken.None);
    }
}
