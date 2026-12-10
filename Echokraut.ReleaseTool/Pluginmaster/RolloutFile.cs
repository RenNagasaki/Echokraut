using System.Globalization;
using System.Text.Json.Nodes;
using Echokraut.ReleaseTool.Json;

namespace Echokraut.ReleaseTool.Pluginmaster;

internal sealed record RolloutFile(
    string Plugin,
    string Version,
    int ApiLevel,
    string DownloadUrl,
    DateTimeOffset BetaSince,
    bool Hold)
{
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public static string PathFor(string rolloutDir, string plugin) => Path.Combine(rolloutDir, plugin + ".json");

    public static RolloutFile Read(string path)
    {
        var json = JsonRead.ParseFile(path, "rollout file") as JsonObject
                   ?? throw new ReleaseToolException($"rollout file {path} is not a JSON object");
        var betaSinceText = JsonRead.String(json, "betaSince") ?? throw Missing(path, "betaSince");
        if (!DateTimeOffset.TryParse(betaSinceText, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var betaSince))
            throw new ReleaseToolException($"rollout file {path} has an invalid betaSince '{betaSinceText}'");

        return new RolloutFile(
            JsonRead.String(json, "plugin") ?? throw Missing(path, "plugin"),
            JsonRead.String(json, "version") ?? throw Missing(path, "version"),
            JsonRead.Int(json, "apiLevel") ?? throw Missing(path, "apiLevel"),
            JsonRead.String(json, "downloadUrl") ?? throw Missing(path, "downloadUrl"),
            betaSince,
            JsonRead.Bool(json, "hold") ?? throw Missing(path, "hold"));
    }

    public void Write(string path) => JsonFileWriter.WriteFile(path, new JsonObject
    {
        ["plugin"] = Plugin,
        ["version"] = Version,
        ["apiLevel"] = ApiLevel,
        ["downloadUrl"] = DownloadUrl,
        ["betaSince"] = FormatTimestamp(BetaSince),
        ["hold"] = Hold,
    });

    public static string FormatTimestamp(DateTimeOffset time) =>
        time.UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture);

    private static ReleaseToolException Missing(string path, string field) =>
        new($"rollout file {path} has no valid '{field}'");
}
