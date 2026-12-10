using System.Globalization;
using Echokraut.ReleaseTool.Cli;
using Echokraut.ReleaseTool.Output;
using Echokraut.ReleaseTool.Pluginmaster;
using Echokraut.ReleaseTool.Versioning;

namespace Echokraut.ReleaseTool.Commands;

internal sealed class PluginmasterPromoteCommand(TimeProvider timeProvider, IToolOutput output) : ICommand
{
    public string Name => "pluginmaster-promote";

    public IReadOnlyCollection<string> Options { get; } = ["pluginmaster", "rollout-dir", "min-age-days"];

    public Task<int> RunAsync(CommandArguments arguments, CancellationToken cancellationToken)
    {
        var pluginmasterPath = arguments.Required("pluginmaster");
        var rolloutDir = arguments.Required("rollout-dir");
        var minAgeText = arguments.Required("min-age-days");
        if (!int.TryParse(minAgeText, NumberStyles.None, CultureInfo.InvariantCulture, out var minAgeDays))
            throw new ReleaseToolException($"--min-age-days '{minAgeText}' is not a whole number of days");

        var document = PluginmasterDocument.Load(pluginmasterPath);
        var rolloutFiles = Directory.Exists(rolloutDir)
            ? Directory.GetFiles(rolloutDir, "*.json").Order(StringComparer.Ordinal).ToList()
            : [];

        var now = timeProvider.GetUtcNow();
        var minAge = TimeSpan.FromDays(minAgeDays);
        var promoted = 0;
        var failed = false;
        foreach (var path in rolloutFiles)
        {
            try
            {
                if (TryPromote(document, path, now, minAge))
                    promoted++;
            }
            catch (ReleaseToolException e)
            {
                output.Error(e.Message);
                failed = true;
            }
        }

        if (promoted > 0)
            document.Save(pluginmasterPath);
        else
            output.Line("nothing to promote");
        return Task.FromResult(failed ? 1 : 0);
    }

    private bool TryPromote(PluginmasterDocument document, string path, DateTimeOffset now, TimeSpan minAge)
    {
        var rollout = RolloutFile.Read(path);
        var entry = document.Find(rollout.Plugin)
                    ?? throw new ReleaseToolException($"rollout file {path}: plugin {rollout.Plugin} is not in the pluginmaster");
        var version = PluginTag.ParseVersion(rollout.Version, $"rollout file {path} version");

        if (rollout.Hold)
        {
            output.Line($"skip {rollout.Plugin}: hold");
            return false;
        }
        if (version == entry.StableVersion)
        {
            output.Line($"skip {rollout.Plugin}: {rollout.Version} already promoted");
            return false;
        }
        if (entry.TestingVersion != version)
        {
            output.Warning($"skip {rollout.Plugin}: testing channel is {entry.TestingVersion?.ToString() ?? "(none)"}, "
                           + $"rollout file says {rollout.Version} (edited by hand?)");
            return false;
        }

        var due = rollout.BetaSince + minAge;
        if (now < due)
        {
            output.Line($"skip {rollout.Plugin}: {rollout.Version} in testing since "
                        + $"{RolloutFile.FormatTimestamp(rollout.BetaSince)}, due {RolloutFile.FormatTimestamp(due)}");
            return false;
        }

        entry.SetStable(rollout.Version, rollout.ApiLevel, rollout.DownloadUrl);
        output.Line($"promoted {rollout.Plugin} {rollout.Version}");
        return true;
    }
}
