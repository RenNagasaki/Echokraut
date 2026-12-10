using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Echokraut.ReleaseTool.Changelog;
using Echokraut.ReleaseTool.Commands;
using Echokraut.ReleaseTool.GitHub;
using Echokraut.ReleaseTool.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace Echokraut.ReleaseTool.Tests;

public sealed class GitHubReleaseCommandTests : IDisposable
{
    private const string Tag = "0.20.1.0";
    private const string Token = "ghp_testtoken0123456789";
    private const long ReleaseId = 7;

    private readonly TempDir _dir = new();
    private readonly FakeGitHubHandler _github = new();
    private readonly ToolHarness _tool = new();
    private readonly string _about;
    private readonly string _changelogs;
    private readonly string _zip;
    private readonly byte[] _zipBytes = Enumerable.Range(0, 2048).Select(i => (byte)(i * 7)).ToArray();
    private string? _token = Token;

    public GitHubReleaseCommandTests()
    {
        _about = _dir.Write("about.json", "{\n  \"schema\": 1,\n  \"repository\": \"RenNagasaki/Echokraut\"\n}\n");
        _changelogs = Path.Combine(_dir.Path, "Changelogs");
        Directory.CreateDirectory(_changelogs);
        File.Copy(Fixtures.ChangelogEnPath, Path.Combine(_changelogs, $"v{Tag}_EN.txt"));
        File.Copy(Fixtures.ChangelogDePath, Path.Combine(_changelogs, $"v{Tag}_DE.txt"));
        _zip = _dir.File("latest.zip");
        File.WriteAllBytes(_zip, _zipBytes);
    }

    public void Dispose() => _dir.Dispose();

    private string LocalDigest => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(_zipBytes));

    private Task<int> RunAsync(params string[] extra)
    {
        var factory = new GitHubReleaseClientFactory(_github, name => name == "GITHUB_PAT" ? _token : null, new FakeTimeProvider());
        string[] args = ["github-release", "--about", _about, "--tag", Tag, "--zip", _zip, "--changelogs", _changelogs, .. extra];
        return _tool.RunAsync(new GitHubReleaseCommand(factory, _tool.Output), args);
    }

    private void TagExists() =>
        _github.On(HttpMethod.Get, $"{GitHubJson.Api}/git/ref/tags/{Tag}", HttpStatusCode.OK, GitHubJson.TagRef(Tag));

    private void ReleaseList(string body, string? link = null) =>
        _github.On(HttpMethod.Get, $"{GitHubJson.Api}/releases?per_page=100", HttpStatusCode.OK, body, link);

    private void UploadAnswers() =>
        _github.On(HttpMethod.Post, GitHubJson.UploadUrl(ReleaseId), HttpStatusCode.Created,
            GitHubJson.Asset(99, "uploaded", _zipBytes.Length, LocalDigest).ToJsonString());

    private void PublishAnswers() =>
        _github.On(HttpMethod.Patch, $"{GitHubJson.Api}/releases/{ReleaseId}", HttpStatusCode.OK,
            GitHubJson.Release(ReleaseId, Tag, draft: false, GitHubJson.Asset(99, "uploaded", _zipBytes.Length, LocalDigest)).ToJsonString());

    private void NewReleaseScenario()
    {
        TagExists();
        ReleaseList(GitHubJson.List(GitHubJson.Release(3, "0.20.0.0", draft: false)));
        _github.On(HttpMethod.Post, $"{GitHubJson.Api}/releases", HttpStatusCode.Created,
            GitHubJson.Release(ReleaseId, Tag, draft: true).ToJsonString());
        UploadAnswers();
        PublishAnswers();
    }

    private string[] RequestLines() => _github.Requests.Select(r => $"{r.Method} {r.Url}").ToArray();

    [Fact]
    public async Task NewRelease_CreatesDraftUploadsThenPublishes_InThisOrder()
    {
        NewReleaseScenario();

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal(
        new[] {
            $"GET {GitHubJson.Api}/git/ref/tags/{Tag}",
            $"GET {GitHubJson.Api}/releases?per_page=100",
            $"POST {GitHubJson.Api}/releases",
            $"POST {GitHubJson.UploadUrl(ReleaseId)}",
            $"PATCH {GitHubJson.Api}/releases/{ReleaseId}",
        }, RequestLines());

        var create = _github.Requests[2].BodyJson;
        Assert.Equal(Tag, (string)create["tag_name"]!);
        Assert.Equal("Echokraut - v.0.20.1.0", (string)create["name"]!);
        Assert.True((bool)create["draft"]!);
        Assert.False(create.ContainsKey("target_commitish"));
        Assert.Equal(new[] {"tag_name", "name", "body", "draft"}, create.Select(p => p.Key).ToArray());

        var upload = _github.Requests[3];
        Assert.Equal("application/zip", upload.ContentType);
        Assert.Equal(_zipBytes, upload.Body);

        var publish = _github.Requests[4].BodyJson;
        Assert.Equal("{\"draft\":false,\"make_latest\":\"true\"}", publish.ToJsonString());

        Assert.EndsWith(GitHubJson.HtmlUrl(Tag) + "\n", _tool.Stdout);
        Assert.Equal("", _tool.Stderr);
    }

    [Fact]
    public async Task NewRelease_BodyIsTheConvertedChangelogsWithGermanInADetailsBlock()
    {
        NewReleaseScenario();

        await RunAsync();

        var body = (string)_github.Requests[2].BodyJson["body"]!;
        var english = ChangelogMarkdownConverter.Convert(File.ReadAllText(Fixtures.ChangelogEnPath));
        var german = ChangelogMarkdownConverter.Convert(File.ReadAllText(Fixtures.ChangelogDePath));
        Assert.Equal($"{english}\n\n<details><summary>Deutsch</summary>\n\n{german}\n\n</details>\n", body);
        Assert.StartsWith(
            "## MAJOR NEW FEATURES\n\n[Voices] Optional: NPCs speak with their own game voice (EchokrauTTS)\n"
            + "For NPCs that are voiced somewhere in the game, EchokrauTTS can now use their voiced lines",
            body);
        Assert.Contains("\n\n<details><summary>Deutsch</summary>\n\n## GROSSE NEUERUNGEN\n\n", body);
        Assert.Contains("\n- Settings -> Voices -> \"Game voice reference\". Switching it on shows a short notice you have "
                        + "to confirm. The recordings are decoded in memory only and never written to disk.\n", body);
        Assert.Contains("\n\n## IMPROVEMENTS\n\n", body);
        Assert.Contains("\n\n## BUG FIXES\n\n", body);
        Assert.Contains("\n\n## VERBESSERUNGEN\n\n", body);
        Assert.Contains("\n\n## FEHLERBEHEBUNGEN\n\n", body);
        Assert.DoesNotContain("CHANGELOG", body);
        Assert.DoesNotMatch(new Regex("^=+$", RegexOptions.Multiline), body);
        Assert.DoesNotMatch(new Regex("^-+$", RegexOptions.Multiline), body);
    }

    [Fact]
    public async Task EveryRequest_CarriesTheFourGitHubHeaders()
    {
        NewReleaseScenario();

        await RunAsync();

        Assert.Equal(5, _github.Requests.Count);
        foreach (var request in _github.Requests)
        {
            Assert.Equal("Echokraut-ReleaseTool", request.Headers["User-Agent"]);
            Assert.Equal("application/vnd.github+json", request.Headers["Accept"]);
            Assert.Equal("2022-11-28", request.Headers["X-GitHub-Api-Version"]);
            Assert.Equal("Bearer " + Token, request.Headers["Authorization"]);
        }
    }

    [Fact]
    public async Task TagNotOnGitHub_IsRefusedWithoutAnyWrite()
    {
        _github.On(HttpMethod.Get, $"{GitHubJson.Api}/git/ref/tags/{Tag}", HttpStatusCode.NotFound, GitHubJson.NotFound);

        var exit = await RunAsync();

        Assert.Equal(1, exit);
        Assert.Equal($"error: tag {Tag} does not exist on GitHub RenNagasaki/Echokraut (tag not mirrored yet)\n", _tool.Stderr);
        Assert.Equal(new[] {$"GET {GitHubJson.Api}/git/ref/tags/{Tag}"}, RequestLines());
    }

    [Fact]
    public async Task PublishedReleaseWithEqualDigest_SendsNoWrite()
    {
        TagExists();
        ReleaseList(GitHubJson.List(GitHubJson.Release(ReleaseId, Tag, draft: false,
            GitHubJson.Asset(5, "uploaded", _zipBytes.Length, LocalDigest))));

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.DoesNotContain(_github.Requests, r => r.IsWrite);
        Assert.Contains("latest.zip already uploaded and identical\n", _tool.Stdout);
        Assert.EndsWith(GitHubJson.HtmlUrl(Tag) + "\n", _tool.Stdout);
    }

    [Fact]
    public async Task PublishedReleaseWithDifferentDigest_IsRefusedWithoutAnyWrite()
    {
        TagExists();
        ReleaseList(GitHubJson.List(GitHubJson.Release(ReleaseId, Tag, draft: false,
            GitHubJson.Asset(5, "uploaded", _zipBytes.Length, "sha256:" + new string('0', 64)))));

        var exit = await RunAsync();

        Assert.Equal(1, exit);
        Assert.Equal(
            $"error: published release {Tag} has a different latest.zip; a published asset is never replaced\n",
            _tool.Stderr);
        Assert.DoesNotContain(_github.Requests, r => r.IsWrite);
    }

    [Fact]
    public async Task DraftWithStarterAsset_DeletesUploadsAndPublishes()
    {
        TagExists();
        ReleaseList(GitHubJson.List(GitHubJson.Release(ReleaseId, Tag, draft: true, GitHubJson.Asset(41, "starter", 0, null))));
        _github.On(HttpMethod.Delete, $"{GitHubJson.Api}/releases/assets/41", HttpStatusCode.NoContent);
        UploadAnswers();
        PublishAnswers();

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal(
        new[] {
            $"DELETE {GitHubJson.Api}/releases/assets/41",
            $"POST {GitHubJson.UploadUrl(ReleaseId)}",
            $"PATCH {GitHubJson.Api}/releases/{ReleaseId}",
        }, _github.Requests.Where(r => r.IsWrite).Select(r => $"{r.Method} {r.Url}").ToArray());
    }

    [Fact]
    public async Task DraftWithDifferentUploadedDigest_DeletesUploadsAndPublishes()
    {
        TagExists();
        ReleaseList(GitHubJson.List(GitHubJson.Release(ReleaseId, Tag, draft: true,
            GitHubJson.Asset(42, "uploaded", _zipBytes.Length, "sha256:" + new string('a', 64)))));
        _github.On(HttpMethod.Delete, $"{GitHubJson.Api}/releases/assets/42", HttpStatusCode.NoContent);
        UploadAnswers();
        PublishAnswers();

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal(
        new[] {
            $"DELETE {GitHubJson.Api}/releases/assets/42",
            $"POST {GitHubJson.UploadUrl(ReleaseId)}",
            $"PATCH {GitHubJson.Api}/releases/{ReleaseId}",
        }, _github.Requests.Where(r => r.IsWrite).Select(r => $"{r.Method} {r.Url}").ToArray());
        Assert.Equal(_zipBytes, _github.Requests.Single(r => r.Url == GitHubJson.UploadUrl(ReleaseId)).Body);
    }

    [Fact]
    public async Task UploadedAssetWithoutDigestAndEqualSize_IsKeptWithAWarning()
    {
        TagExists();
        ReleaseList(GitHubJson.List(GitHubJson.Release(ReleaseId, Tag, draft: false,
            GitHubJson.Asset(5, "uploaded", _zipBytes.Length, null))));

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.DoesNotContain(_github.Requests, r => r.IsWrite);
        Assert.Equal(
            $"warning: GitHub reports no digest for latest.zip; kept because the size matches ({_zipBytes.Length} bytes)\n",
            _tool.Stderr);
    }

    [Fact]
    public async Task BodyOverTheLimit_IsRefusedBeforeAnyRequest()
    {
        var huge = "================\nIMPROVEMENTS\n================\n\n" + string.Join("\n", Enumerable.Repeat("- " + new string('x', 998), 130));
        File.WriteAllText(Path.Combine(_changelogs, $"v{Tag}_EN.txt"), huge);

        var exit = await RunAsync();

        Assert.Equal(1, exit);
        Assert.Matches(@"^error: release body has \d+ characters, more than the 125000 GitHub accepts\n$", _tool.Stderr);
        Assert.Empty(_github.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.UnprocessableEntity, "422")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    public async Task GitHubError_ExitsOneWithTheStatusAndNeverPrintsTheToken(HttpStatusCode status, string code)
    {
        TagExists();
        ReleaseList(GitHubJson.List());
        _github.On(HttpMethod.Post, $"{GitHubJson.Api}/releases", status,
            $"{{\"message\":\"Validation Failed for {Token}\",\"errors\":[{{\"resource\":\"Release\",\"code\":\"already_exists\",\"field\":\"tag_name\"}}]}}");

        var exit = await RunAsync();

        Assert.Equal(1, exit);
        Assert.StartsWith($"error: GitHub POST /repos/RenNagasaki/Echokraut/releases answered {code} ", _tool.Stderr);
        Assert.Contains("(already_exists)", _tool.Stderr);
        Assert.DoesNotContain(Token, _tool.Stderr + _tool.Stdout);
        Assert.Single(_tool.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task NewerPublishedPluginRelease_IsRefusedBeforeAnyWrite()
    {
        TagExists();
        ReleaseList(GitHubJson.List(
            GitHubJson.Release(10, "0.20.2.0", draft: false),
            GitHubJson.Release(3, "0.20.0.0", draft: false)));

        var exit = await RunAsync();

        Assert.Equal(1, exit);
        Assert.Equal($"error: published release 0.20.2.0 is newer than {Tag}; an older tag must never become Latest\n", _tool.Stderr);
        Assert.DoesNotContain(_github.Requests, r => r.IsWrite);
    }

    [Fact]
    public async Task HigherInstallerTagsAndDrafts_DoNotBlockTheRelease()
    {
        TagExists();
        ReleaseList(GitHubJson.List(
            GitHubJson.Release(20, "ELI-9.9.9.9", draft: false),
            GitHubJson.Release(21, "EK-9.9.9.9", draft: false),
            GitHubJson.Release(22, "0.21.0.0", draft: true)));
        _github.On(HttpMethod.Post, $"{GitHubJson.Api}/releases", HttpStatusCode.Created,
            GitHubJson.Release(ReleaseId, Tag, draft: true).ToJsonString());
        UploadAnswers();
        PublishAnswers();

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal($"PATCH {GitHubJson.Api}/releases/{ReleaseId}", RequestLines()[^1]);
    }

    [Fact]
    public async Task DraftOnTheSecondPage_IsFoundThroughTheLinkHeader()
    {
        TagExists();
        var page2 = "https://api.github.com/repositories/123/releases?per_page=100&page=2";
        ReleaseList(GitHubJson.List(GitHubJson.Release(3, "0.20.0.0", draft: false)),
            $"<{page2}>; rel=\"next\", <{page2}>; rel=\"last\"");
        _github.On(HttpMethod.Get, page2, HttpStatusCode.OK,
            GitHubJson.List(GitHubJson.Release(ReleaseId, Tag, draft: true)),
            "<https://api.github.com/repositories/123/releases?per_page=100&page=1>; rel=\"prev\"");
        UploadAnswers();
        PublishAnswers();

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal(
        new[] {
            $"GET {GitHubJson.Api}/git/ref/tags/{Tag}",
            $"GET {GitHubJson.Api}/releases?per_page=100",
            $"GET {page2}",
            $"POST {GitHubJson.UploadUrl(ReleaseId)}",
            $"PATCH {GitHubJson.Api}/releases/{ReleaseId}",
        }, RequestLines());
    }

    [Fact]
    public async Task Repository_ComesFromTheAboutFile()
    {
        File.WriteAllText(_about, "{\n  \"repository\": \"example-owner/example-repo\"\n}\n");
        _github.On(HttpMethod.Get, $"https://api.github.com/repos/example-owner/example-repo/git/ref/tags/{Tag}",
            HttpStatusCode.NotFound, GitHubJson.NotFound);

        var exit = await RunAsync();

        Assert.Equal(1, exit);
        Assert.Equal(new[] {$"GET https://api.github.com/repos/example-owner/example-repo/git/ref/tags/{Tag}"}, RequestLines());
    }

    [Fact]
    public async Task PrintDownloadUrl_PrintsTheUrlAndSendsNoRequest()
    {
        File.WriteAllText(_about, "{\n  \"repository\": \"example-owner/example-repo\"\n}\n");
        _token = null;
        var factory = new GitHubReleaseClientFactory(_github, _ => null, new FakeTimeProvider());

        var exit = await _tool.RunAsync(new GitHubReleaseCommand(factory, _tool.Output),
            "github-release", "--about", _about, "--tag", Tag, "--print-download-url");

        Assert.Equal(0, exit);
        Assert.Equal($"https://github.com/example-owner/example-repo/releases/download/{Tag}/latest.zip\n", _tool.Stdout);
        Assert.Empty(_github.Requests);
    }

    [Fact]
    public async Task MissingToken_IsRefusedWithoutAnyRequest()
    {
        _token = null;

        var exit = await RunAsync();

        Assert.Equal(1, exit);
        Assert.Equal("error: environment variable GITHUB_PAT is not set\n", _tool.Stderr);
        Assert.Empty(_github.Requests);
    }

    [Fact]
    public async Task EnvOut_ReceivesTheReleaseUrl()
    {
        NewReleaseScenario();
        var envOut = _dir.File("github.env");

        var exit = await RunAsync("--env-out", envOut);

        Assert.Equal(0, exit);
        Assert.Equal($"RELEASE_URL={GitHubJson.HtmlUrl(Tag)}\n", File.ReadAllText(envOut));
    }

    [Fact]
    public async Task NonPluginTag_IsRefusedBeforeAnyRequest()
    {
        var factory = new GitHubReleaseClientFactory(_github, _ => Token, new FakeTimeProvider());

        var exit = await _tool.RunAsync(new GitHubReleaseCommand(factory, _tool.Output),
            "github-release", "--about", _about, "--tag", "ELI-1.3.5.0", "--zip", _zip, "--changelogs", _changelogs);

        Assert.Equal(1, exit);
        Assert.Equal("error: 'ELI-1.3.5.0' is not a plugin tag (expected four numbers like 0.20.1.0)\n", _tool.Stderr);
        Assert.Empty(_github.Requests);
    }
}
