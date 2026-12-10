namespace Echokraut.ReleaseTool.Changelog;

internal static class ReleaseBodyBuilder
{
    // Assumed GitHub limit for a release body; the REST docs do not state one.
    public const int MaxBodyLength = 125000;

    public static string ChangelogPath(string changelogDir, string tag, string language) =>
        Path.Combine(changelogDir, $"v{tag}_{language}.txt");

    public static string Build(string changelogDir, string tag)
    {
        var english = ChangelogMarkdownConverter.Convert(ReadChangelog(changelogDir, tag, "EN"));
        var german = ChangelogMarkdownConverter.Convert(ReadChangelog(changelogDir, tag, "DE"));
        var body = $"{english}\n\n<details><summary>Deutsch</summary>\n\n{german}\n\n</details>\n";
        if (body.Length > MaxBodyLength)
            throw new ReleaseToolException(
                $"release body has {body.Length} characters, more than the {MaxBodyLength} GitHub accepts");
        return body;
    }

    private static string ReadChangelog(string changelogDir, string tag, string language)
    {
        var path = ChangelogPath(changelogDir, tag, language);
        if (!File.Exists(path))
            throw new ReleaseToolException($"changelog {path} does not exist");
        return File.ReadAllText(path);
    }
}
