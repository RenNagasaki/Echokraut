using System.Text.Json.Nodes;
using Echokraut.ReleaseTool.Json;

namespace Echokraut.ReleaseTool.GitHub;

internal sealed record GitHubAsset(long Id, string Name, string State, long Size, string? Digest)
{
    public static GitHubAsset FromJson(JsonObject json) => new(
        JsonRead.Long(json, "id") ?? throw Missing("asset", "id"),
        JsonRead.String(json, "name") ?? throw Missing("asset", "name"),
        JsonRead.String(json, "state") ?? throw Missing("asset", "state"),
        JsonRead.Long(json, "size") ?? throw Missing("asset", "size"),
        JsonRead.String(json, "digest"));

    internal static ReleaseToolException Missing(string what, string field) =>
        new($"GitHub {what} answer has no '{field}'");
}

internal sealed record GitHubRelease(
    long Id,
    string TagName,
    bool Draft,
    string HtmlUrl,
    string UploadUrl,
    IReadOnlyList<GitHubAsset> Assets)
{
    public static GitHubRelease FromJson(JsonObject json)
    {
        var assets = json["assets"] is JsonArray array
            ? array.OfType<JsonObject>().Select(GitHubAsset.FromJson).ToList()
            : [];
        return new GitHubRelease(
            JsonRead.Long(json, "id") ?? throw GitHubAsset.Missing("release", "id"),
            JsonRead.String(json, "tag_name") ?? throw GitHubAsset.Missing("release", "tag_name"),
            JsonRead.Bool(json, "draft") ?? throw GitHubAsset.Missing("release", "draft"),
            JsonRead.String(json, "html_url") ?? throw GitHubAsset.Missing("release", "html_url"),
            JsonRead.String(json, "upload_url") ?? throw GitHubAsset.Missing("release", "upload_url"),
            assets);
    }
}
