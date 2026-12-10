using System.Text.Json.Nodes;

namespace Echokraut.ReleaseTool.Tests.TestSupport;

// Shapes follow the GitHub REST answers for releases and release assets (2022-11-28).
internal static class GitHubJson
{
    public const string Repository = "RenNagasaki/Echokraut";
    public const string Api = "https://api.github.com/repos/" + Repository;

    public static string UploadUrlTemplate(long releaseId) =>
        $"https://uploads.github.com/repos/{Repository}/releases/{releaseId}/assets{{?name,label}}";

    public static string UploadUrl(long releaseId) =>
        $"https://uploads.github.com/repos/{Repository}/releases/{releaseId}/assets?name=latest.zip";

    public static string HtmlUrl(string tag) => $"https://github.com/{Repository}/releases/tag/{tag}";

    public static JsonObject Asset(long id, string state, long size, string? digest, string name = "latest.zip") => new()
    {
        ["url"] = $"{Api}/releases/assets/{id}",
        ["id"] = id,
        ["node_id"] = "RA_kwDOAsset" + id,
        ["name"] = name,
        ["label"] = null,
        ["content_type"] = "application/zip",
        ["state"] = state,
        ["size"] = size,
        ["digest"] = digest,
        ["download_count"] = 0,
        ["created_at"] = "2026-12-10T08:00:00Z",
        ["updated_at"] = "2026-12-10T08:00:01Z",
        ["browser_download_url"] = $"https://github.com/{Repository}/releases/download/x/{name}",
    };

    public static JsonObject Release(long id, string tag, bool draft, params JsonObject[] assets) => new()
    {
        ["url"] = $"{Api}/releases/{id}",
        ["assets_url"] = $"{Api}/releases/{id}/assets",
        ["upload_url"] = UploadUrlTemplate(id),
        ["html_url"] = draft ? $"https://github.com/{Repository}/releases/tag/untagged-{id}" : HtmlUrl(tag),
        ["id"] = id,
        ["node_id"] = "RE_kwDORelease" + id,
        ["tag_name"] = tag,
        ["target_commitish"] = "main",
        ["name"] = $"Echokraut - v.{tag}",
        ["draft"] = draft,
        ["prerelease"] = false,
        ["created_at"] = "2026-12-10T08:00:00Z",
        ["published_at"] = draft ? null : "2026-12-10T08:00:00Z",
        ["assets"] = new JsonArray(assets.Select(a => (JsonNode)a).ToArray()),
        ["body"] = "",
    };

    public static string List(params JsonObject[] releases) =>
        new JsonArray(releases.Select(r => (JsonNode)r).ToArray()).ToJsonString();

    public static string TagRef(string tag) => new JsonObject
    {
        ["ref"] = $"refs/tags/{tag}",
        ["node_id"] = "REF_kwDO",
        ["url"] = $"{Api}/git/refs/tags/{tag}",
        ["object"] = new JsonObject { ["sha"] = "0123456789abcdef0123456789abcdef01234567", ["type"] = "commit" },
    }.ToJsonString();

    public const string NotFound =
        "{\"message\":\"Not Found\",\"documentation_url\":\"https://docs.github.com/rest\",\"status\":\"404\"}";
}
