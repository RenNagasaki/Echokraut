namespace Echokraut.ReleaseTool.GitHub;

internal interface IGitHubReleaseClient
{
    Task<bool> TagExistsAsync(string tag, CancellationToken cancellationToken);

    Task<IReadOnlyList<GitHubRelease>> ListReleasesAsync(CancellationToken cancellationToken);

    Task<GitHubRelease> CreateDraftReleaseAsync(string tag, string name, string body, CancellationToken cancellationToken);

    Task DeleteAssetAsync(long assetId, CancellationToken cancellationToken);

    Task<GitHubAsset> UploadAssetAsync(GitHubRelease release, string assetName, string filePath, CancellationToken cancellationToken);

    Task<GitHubRelease> PublishAsync(long releaseId, CancellationToken cancellationToken);
}
