namespace Echokraut.ReleaseTool.GitHub;

internal sealed class GitHubReleaseClientFactory(
    HttpMessageHandler handler,
    Func<string, string?> readEnvironment,
    TimeProvider timeProvider) : IGitHubReleaseClientFactory
{
    public const string TokenVariable = "GITHUB_PAT";

    public IGitHubReleaseClient Create(string repository)
    {
        var token = readEnvironment(TokenVariable);
        if (string.IsNullOrWhiteSpace(token))
            throw new ReleaseToolException($"environment variable {TokenVariable} is not set");
        return new GitHubReleaseClient(handler, repository, token, timeProvider);
    }
}
