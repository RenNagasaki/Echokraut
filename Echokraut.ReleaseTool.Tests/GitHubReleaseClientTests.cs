using System.Net;
using Echokraut.ReleaseTool.GitHub;
using Echokraut.ReleaseTool.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace Echokraut.ReleaseTool.Tests;

public sealed class GitHubReleaseClientTests : IDisposable
{
    private const string Token = "ghp_clienttoken";
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new();

    public void Dispose() => _dir.Dispose();

    private sealed class HangingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    private static GitHubRelease DraftRelease() =>
        GitHubRelease.FromJson(GitHubJson.Release(7, "0.20.1.0", draft: true));

    [Fact]
    public async Task Request_TimesOutAfterThirtySeconds()
    {
        var handler = new HangingHandler();
        var client = new GitHubReleaseClient(handler, GitHubJson.Repository, Token, _time);

        var pending = client.ListReleasesAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.False(pending.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAsync<ReleaseToolException>(() => pending);
        Assert.Equal("GitHub GET /repos/RenNagasaki/Echokraut/releases timed out after 30 s", error.Message);
    }

    [Fact]
    public async Task Upload_GetsThreeHundredSeconds()
    {
        var zip = _dir.Write("latest.zip", "zip");
        var handler = new HangingHandler();
        var client = new GitHubReleaseClient(handler, GitHubJson.Repository, Token, _time);

        var pending = client.UploadAssetAsync(DraftRelease(), "latest.zip", zip, CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(299));
        Assert.False(pending.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAsync<ReleaseToolException>(() => pending);
        Assert.Equal("GitHub POST /repos/RenNagasaki/Echokraut/releases/7/assets timed out after 300 s", error.Message);
    }

    [Fact]
    public async Task PaginationLinkToAnotherHost_IsRefused()
    {
        var github = new FakeGitHubHandler();
        github.On(HttpMethod.Get, $"{GitHubJson.Api}/releases?per_page=100", HttpStatusCode.OK, GitHubJson.List(),
            "<https://example.org/steal?page=2>; rel=\"next\"");
        var client = new GitHubReleaseClient(github, GitHubJson.Repository, Token, _time);

        var error = await Assert.ThrowsAsync<ReleaseToolException>(() => client.ListReleasesAsync(CancellationToken.None));

        Assert.Equal("GitHub pagination link 'https://example.org/steal?page=2' is not on https://api.github.com/", error.Message);
        Assert.Single(github.Requests);
    }

    [Fact]
    public async Task UploadUrlOnAnotherHost_IsRefusedWithoutARequest()
    {
        var zip = _dir.Write("latest.zip", "zip");
        var github = new FakeGitHubHandler();
        var client = new GitHubReleaseClient(github, GitHubJson.Repository, Token, _time);
        var release = DraftRelease() with { UploadUrl = "https://example.org/upload{?name,label}" };

        var error = await Assert.ThrowsAsync<ReleaseToolException>(
            () => client.UploadAssetAsync(release, "latest.zip", zip, CancellationToken.None));

        Assert.Equal("GitHub upload_url 'https://example.org/upload' is not on https://uploads.github.com/", error.Message);
        Assert.Empty(github.Requests);
    }

    [Fact]
    public async Task TagExists_IsFalseOnlyFor404()
    {
        var github = new FakeGitHubHandler();
        github.On(HttpMethod.Get, $"{GitHubJson.Api}/git/ref/tags/1.0.0.0", HttpStatusCode.OK, GitHubJson.TagRef("1.0.0.0"));
        github.On(HttpMethod.Get, $"{GitHubJson.Api}/git/ref/tags/2.0.0.0", HttpStatusCode.NotFound, GitHubJson.NotFound);
        github.On(HttpMethod.Get, $"{GitHubJson.Api}/git/ref/tags/3.0.0.0", HttpStatusCode.Unauthorized,
            "{\"message\":\"Bad credentials\"}");
        var client = new GitHubReleaseClient(github, GitHubJson.Repository, Token, _time);

        Assert.True(await client.TagExistsAsync("1.0.0.0", CancellationToken.None));
        Assert.False(await client.TagExistsAsync("2.0.0.0", CancellationToken.None));
        var error = await Assert.ThrowsAsync<ReleaseToolException>(() => client.TagExistsAsync("3.0.0.0", CancellationToken.None));
        Assert.Equal("GitHub GET /repos/RenNagasaki/Echokraut/git/ref/tags/3.0.0.0 answered 401 Unauthorized: Bad credentials",
            error.Message);
    }

    [Fact]
    public async Task ListReleases_ReadsAssetsWithStateSizeAndDigest()
    {
        var github = new FakeGitHubHandler();
        github.On(HttpMethod.Get, $"{GitHubJson.Api}/releases?per_page=100", HttpStatusCode.OK, GitHubJson.List(
            GitHubJson.Release(7, "0.20.1.0", draft: true,
                GitHubJson.Asset(41, "starter", 0, null),
                GitHubJson.Asset(42, "uploaded", 1234, "sha256:abc", name: "other.zip"))));
        var client = new GitHubReleaseClient(github, GitHubJson.Repository, Token, _time);

        var release = Assert.Single(await client.ListReleasesAsync(CancellationToken.None));

        Assert.Equal((7L, "0.20.1.0", true), (release.Id, release.TagName, release.Draft));
        Assert.Equal(GitHubJson.UploadUrlTemplate(7), release.UploadUrl);
        Assert.Equal(
            [new GitHubAsset(41, "latest.zip", "starter", 0, null), new GitHubAsset(42, "other.zip", "uploaded", 1234, "sha256:abc")],
            release.Assets);
    }
}
