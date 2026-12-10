using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Echokraut.ReleaseTool.Json;

namespace Echokraut.ReleaseTool.GitHub;

internal sealed class GitHubReleaseClient : IGitHubReleaseClient
{
    public const string ApiBase = "https://api.github.com/";
    public const string UploadBase = "https://uploads.github.com/";
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan UploadTimeout = TimeSpan.FromSeconds(300);

    private static readonly Regex NextLink = new("<([^>]+)>\\s*;\\s*rel=\"next\"", RegexOptions.CultureInvariant);

    private readonly HttpClient _http;
    private readonly string _repository;
    private readonly string _token;
    private readonly TimeProvider _timeProvider;

    public GitHubReleaseClient(HttpMessageHandler handler, string repository, string token, TimeProvider timeProvider)
    {
        _http = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        _repository = repository;
        _token = token;
        _timeProvider = timeProvider;
    }

    public async Task<bool> TagExistsAsync(string tag, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, Api($"git/ref/tags/{tag}"), null, RequestTimeout,
            cancellationToken, HttpStatusCode.NotFound);
        return response.Status != HttpStatusCode.NotFound;
    }

    public async Task<IReadOnlyList<GitHubRelease>> ListReleasesAsync(CancellationToken cancellationToken)
    {
        var releases = new List<GitHubRelease>();
        Uri? next = Api("releases?per_page=100");
        while (next != null)
        {
            var response = await SendAsync(HttpMethod.Get, next, null, RequestTimeout, cancellationToken);
            if (JsonRead.ParseText(response.Body, "GitHub release list") is not JsonArray page)
                throw new ReleaseToolException("GitHub release list is not a JSON array");
            releases.AddRange(page.OfType<JsonObject>().Select(GitHubRelease.FromJson));
            next = NextPage(response.Link);
        }
        return releases;
    }

    public async Task<GitHubRelease> CreateDraftReleaseAsync(string tag, string name, string body, CancellationToken cancellationToken)
    {
        var payload = new JsonObject
        {
            ["tag_name"] = tag,
            ["name"] = name,
            ["body"] = body,
            ["draft"] = true,
        };
        var response = await SendAsync(HttpMethod.Post, Api("releases"), JsonContent(payload), RequestTimeout, cancellationToken);
        return ParseRelease(response.Body);
    }

    public async Task DeleteAssetAsync(long assetId, CancellationToken cancellationToken) =>
        await SendAsync(HttpMethod.Delete, Api($"releases/assets/{assetId}"), null, RequestTimeout, cancellationToken);

    public async Task<GitHubAsset> UploadAssetAsync(GitHubRelease release, string assetName, string filePath,
        CancellationToken cancellationToken)
    {
        var template = release.UploadUrl;
        var brace = template.IndexOf('{', StringComparison.Ordinal);
        var target = brace >= 0 ? template[..brace] : template;
        if (!target.StartsWith(UploadBase, StringComparison.Ordinal))
            throw new ReleaseToolException($"GitHub upload_url '{target}' is not on {UploadBase}");

        await using var file = File.OpenRead(filePath);
        var content = new StreamContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        var uri = new Uri($"{target}?name={Uri.EscapeDataString(assetName)}");
        var response = await SendAsync(HttpMethod.Post, uri, content, UploadTimeout, cancellationToken);
        return JsonRead.ParseText(response.Body, "GitHub upload answer") is JsonObject asset
            ? GitHubAsset.FromJson(asset)
            : throw new ReleaseToolException("GitHub upload answer is not a JSON object");
    }

    public async Task<GitHubRelease> PublishAsync(long releaseId, CancellationToken cancellationToken)
    {
        var payload = new JsonObject { ["draft"] = false, ["make_latest"] = "true" };
        var response = await SendAsync(HttpMethod.Patch, Api($"releases/{releaseId}"), JsonContent(payload),
            RequestTimeout, cancellationToken);
        return ParseRelease(response.Body);
    }

    private Uri Api(string pathAndQuery) => new($"{ApiBase}repos/{_repository}/{pathAndQuery}");

    private static Uri? NextPage(string? linkHeader)
    {
        if (linkHeader == null)
            return null;
        var match = NextLink.Match(linkHeader);
        if (!match.Success)
            return null;
        var next = match.Groups[1].Value;
        // The token goes along with every request, so a next link must stay on the API host.
        if (!next.StartsWith(ApiBase, StringComparison.Ordinal))
            throw new ReleaseToolException($"GitHub pagination link '{next}' is not on {ApiBase}");
        return new Uri(next);
    }

    private static GitHubRelease ParseRelease(string body) =>
        JsonRead.ParseText(body, "GitHub release answer") is JsonObject release
            ? GitHubRelease.FromJson(release)
            : throw new ReleaseToolException("GitHub release answer is not a JSON object");

    private static StringContent JsonContent(JsonNode payload) =>
        new(payload.ToJsonString(), Encoding.UTF8, "application/json");

    private async Task<GitHubResponse> SendAsync(HttpMethod method, Uri uri, HttpContent? content, TimeSpan timeout,
        CancellationToken cancellationToken, params HttpStatusCode[] alsoAccepted)
    {
        using var request = new HttpRequestMessage(method, uri);
        request.Content = content;
        request.Headers.UserAgent.ParseAdd("Echokraut-ReleaseTool");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);

        using var timeoutSource = new CancellationTokenSource(timeout, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
        try
        {
            using var response = await _http.SendAsync(request, linked.Token);
            var body = await response.Content.ReadAsStringAsync(linked.Token);
            var link = response.Headers.TryGetValues("Link", out var values) ? string.Join(", ", values) : null;
            if (!response.IsSuccessStatusCode && !alsoAccepted.Contains(response.StatusCode))
                throw new ReleaseToolException(
                    Scrub($"GitHub {method} {uri.AbsolutePath} answered {(int)response.StatusCode} {response.ReasonPhrase}: {ErrorMessage(body)}"));
            return new GitHubResponse(response.StatusCode, body, link);
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new ReleaseToolException($"GitHub {method} {uri.AbsolutePath} timed out after {timeout.TotalSeconds:0} s");
        }
        catch (HttpRequestException e)
        {
            throw new ReleaseToolException(Scrub($"GitHub {method} {uri.AbsolutePath} failed: {e.Message}"));
        }
    }

    private static string ErrorMessage(string body)
    {
        try
        {
            if (JsonNode.Parse(body) is JsonObject json && JsonRead.String(json, "message") is { } message)
            {
                var details = json["errors"] is JsonArray errors
                    ? string.Join("; ", errors.OfType<JsonObject>()
                        .Select(e => JsonRead.String(e, "message") ?? JsonRead.String(e, "code"))
                        .Where(text => text != null))
                    : "";
                return details.Length > 0 ? $"{message} ({details})" : message;
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }
        return body.Length > 200 ? body[..200] : body;
    }

    private string Scrub(string text) => text.Replace(_token, "***", StringComparison.Ordinal);

    private sealed record GitHubResponse(HttpStatusCode Status, string Body, string? Link);
}
