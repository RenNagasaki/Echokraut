using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Echokraut.ReleaseTool.Json;

namespace Echokraut.ReleaseTool.GitHub;

internal static class AboutFile
{
    private static readonly Regex RepositoryPattern =
        new(@"^[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?/[A-Za-z0-9._-]+\z", RegexOptions.CultureInvariant);

    public static string ReadRepository(string path)
    {
        var json = JsonRead.ParseFile(path, "about file") as JsonObject
                   ?? throw new ReleaseToolException($"about file {path} is not a JSON object");
        var repository = JsonRead.String(json, "repository");
        if (repository == null || !RepositoryPattern.IsMatch(repository) || repository.EndsWith("/..", StringComparison.Ordinal)
            || repository.EndsWith("/.", StringComparison.Ordinal))
            throw new ReleaseToolException($"about file {path} has no valid 'repository' (expected owner/name)");
        return repository;
    }
}
