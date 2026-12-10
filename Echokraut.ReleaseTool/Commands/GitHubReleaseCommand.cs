using System.Security.Cryptography;
using Echokraut.ReleaseTool.Changelog;
using Echokraut.ReleaseTool.Cli;
using Echokraut.ReleaseTool.GitHub;
using Echokraut.ReleaseTool.Output;
using Echokraut.ReleaseTool.Versioning;

namespace Echokraut.ReleaseTool.Commands;

internal sealed class GitHubReleaseCommand(IGitHubReleaseClientFactory clientFactory, IToolOutput output) : ICommand
{
    public const string AssetName = "latest.zip";

    public string Name => "github-release";

    public IReadOnlyCollection<string> Options { get; } =
        ["about", "tag", "zip", "changelogs", "env-out", "print-download-url"];

    public async Task<int> RunAsync(CommandArguments arguments, CancellationToken cancellationToken)
    {
        var repository = AboutFile.ReadRepository(arguments.Required("about"));
        var tag = arguments.Required("tag");
        var version = PluginTag.Parse(tag);

        if (arguments.HasFlag("print-download-url"))
        {
            output.Line($"https://github.com/{repository}/releases/download/{tag}/{AssetName}");
            return 0;
        }

        var zip = arguments.Required("zip");
        var changelogs = arguments.Required("changelogs");
        var envOut = arguments.Optional("env-out");
        if (!File.Exists(zip))
            throw new ReleaseToolException($"zip {zip} does not exist");
        var body = ReleaseBodyBuilder.Build(changelogs, tag);
        var local = LocalZip.Read(zip);

        var client = clientFactory.Create(repository);
        if (!await client.TagExistsAsync(tag, cancellationToken))
            throw new ReleaseToolException($"tag {tag} does not exist on GitHub {repository} (tag not mirrored yet)");

        var releases = await client.ListReleasesAsync(cancellationToken);
        var newer = releases
            .Where(r => !r.Draft && PluginTag.IsPluginTag(r.TagName) && Version.Parse(r.TagName) > version)
            .Select(r => r.TagName)
            .FirstOrDefault();
        if (newer != null)
            throw new ReleaseToolException($"published release {newer} is newer than {tag}; an older tag must never become Latest");

        var release = releases.FirstOrDefault(r => r.TagName == tag);
        if (release == null)
        {
            release = await client.CreateDraftReleaseAsync(tag, $"Echokraut - v.{tag}", body, cancellationToken);
            output.Line($"created draft release {tag}");
        }

        await EnsureAssetAsync(client, release, zip, local, cancellationToken);

        if (release.Draft)
        {
            release = await client.PublishAsync(release.Id, cancellationToken);
            output.Line($"published release {tag} as Latest");
        }
        else
        {
            output.Line($"release {tag} was already published, left unchanged");
        }

        output.Line(release.HtmlUrl);
        if (envOut != null)
            EnvFile.Write(envOut, [new("RELEASE_URL", release.HtmlUrl)]);
        return 0;
    }

    private async Task EnsureAssetAsync(IGitHubReleaseClient client, GitHubRelease release, string zip, LocalZip local,
        CancellationToken cancellationToken)
    {
        var asset = release.Assets.FirstOrDefault(a => a.Name == AssetName);
        if (asset == null)
        {
            await UploadAsync(client, release, zip, cancellationToken);
            return;
        }

        if (asset.State != "uploaded")
        {
            await client.DeleteAssetAsync(asset.Id, cancellationToken);
            output.Line($"deleted incomplete {AssetName} (state {asset.State})");
            await UploadAsync(client, release, zip, cancellationToken);
            return;
        }

        if (asset.Size == local.Size)
        {
            if (asset.Digest == null)
            {
                output.Warning($"GitHub reports no digest for {AssetName}; kept because the size matches ({local.Size} bytes)");
                return;
            }
            if (string.Equals(asset.Digest, local.Digest, StringComparison.OrdinalIgnoreCase))
            {
                output.Line($"{AssetName} already uploaded and identical");
                return;
            }
        }

        if (!release.Draft)
            throw new ReleaseToolException(
                $"published release {release.TagName} has a different {AssetName}; a published asset is never replaced");

        await client.DeleteAssetAsync(asset.Id, cancellationToken);
        output.Line($"deleted different {AssetName} from the draft");
        await UploadAsync(client, release, zip, cancellationToken);
    }

    private async Task UploadAsync(IGitHubReleaseClient client, GitHubRelease release, string zip, CancellationToken cancellationToken)
    {
        var uploaded = await client.UploadAssetAsync(release, AssetName, zip, cancellationToken);
        output.Line($"uploaded {AssetName} ({uploaded.Size} bytes)");
    }

    private sealed record LocalZip(long Size, string Digest)
    {
        public static LocalZip Read(string path)
        {
            using var stream = File.OpenRead(path);
            var hash = SHA256.HashData(stream);
            return new LocalZip(stream.Length, "sha256:" + Convert.ToHexStringLower(hash));
        }
    }
}
