namespace Echokraut.ReleaseTool.GitHub;

internal interface IGitHubReleaseClientFactory
{
    IGitHubReleaseClient Create(string repository);
}
