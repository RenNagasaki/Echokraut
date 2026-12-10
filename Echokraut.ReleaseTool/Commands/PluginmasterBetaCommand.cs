using System.Globalization;
using Echokraut.ReleaseTool.Cli;
using Echokraut.ReleaseTool.Output;
using Echokraut.ReleaseTool.Pluginmaster;
using Echokraut.ReleaseTool.Versioning;

namespace Echokraut.ReleaseTool.Commands;

internal sealed class PluginmasterBetaCommand(TimeProvider timeProvider, IToolOutput output) : ICommand
{
    public string Name => "pluginmaster-beta";

    public IReadOnlyCollection<string> Options { get; } =
        ["pluginmaster", "rollout-dir", "plugin", "tag", "api-level", "download-url", "dry-run"];

    public Task<int> RunAsync(CommandArguments arguments, CancellationToken cancellationToken)
    {
        var pluginmasterPath = arguments.Required("pluginmaster");
        var rolloutDir = arguments.Required("rollout-dir");
        var plugin = arguments.Required("plugin");
        var tag = arguments.Required("tag");
        var apiLevel = ParseApiLevel(arguments.Required("api-level"));
        var downloadUrl = ParseDownloadUrl(arguments.Required("download-url"));
        var dryRun = arguments.HasFlag("dry-run");
        var version = PluginTag.Parse(tag);

        var document = PluginmasterDocument.Load(pluginmasterPath);
        var entry = document.Find(plugin)
                    ?? throw new ReleaseToolException($"plugin {plugin} is not in {pluginmasterPath}");
        var stable = entry.StableVersion;
        var testing = entry.TestingVersion;
        if (version < stable)
            throw new ReleaseToolException($"{tag} is older than the stable version {stable} of {plugin}");
        if (testing != null && version < testing)
            throw new ReleaseToolException($"{tag} is older than the testing version {testing} of {plugin}");

        var rolloutPath = RolloutFile.PathFor(rolloutDir, plugin);
        var existing = File.Exists(rolloutPath) ? RolloutFile.Read(rolloutPath) : null;

        if (version == stable)
        {
            output.Line("already promoted");
            return Task.FromResult(0);
        }
        if (testing == version && existing?.Version == tag)
        {
            output.Line($"testing channel already at {tag}");
            return Task.FromResult(0);
        }

        var hold = existing?.Hold == true;
        var rollout = new RolloutFile(plugin, tag, apiLevel, downloadUrl, timeProvider.GetUtcNow(), hold);
        entry.SetTesting(tag, apiLevel, downloadUrl);
        if (!dryRun)
        {
            document.Save(pluginmasterPath);
            Directory.CreateDirectory(rolloutDir);
            rollout.Write(rolloutPath);
        }

        output.Line($"testing channel of {plugin} set to {tag} (Dalamud API level {apiLevel})");
        output.Line($"rollout file {rolloutPath}: betaSince {RolloutFile.FormatTimestamp(rollout.BetaSince)}");
        if (hold)
            output.Line("hold kept");
        return Task.FromResult(0);
    }

    private static int ParseApiLevel(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var level) && level > 0
            ? level
            : throw new ReleaseToolException($"--api-level '{text}' is not a positive number");

    private static string ParseDownloadUrl(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? text
            : throw new ReleaseToolException($"--download-url '{text}' is not an https URL");
}
