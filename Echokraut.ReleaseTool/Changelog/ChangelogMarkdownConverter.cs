using System.Text.RegularExpressions;

namespace Echokraut.ReleaseTool.Changelog;

// Port of .github/scripts/post-changelog-to-discord.py (section parsing and body conversion),
// with "## <title>" headings instead of Discord embed titles and "- " list items.
internal static class ChangelogMarkdownConverter
{
    private const char ByteOrderMark = (char)0xFEFF;
    private static readonly Regex Divider = new("^=+$", RegexOptions.CultureInvariant);
    private static readonly Regex FeatureMarker = new(@"^\[(NEW|NEU|UI|FIX|BUG)\]\s+(.+)$", RegexOptions.CultureInvariant);
    private static readonly Regex Bullet = new("^(?:  )?- (.+)$", RegexOptions.CultureInvariant);
    private static readonly string[] HeaderKeywords = ["CHANGELOG", "RELEASE-TAG", "RELEASE TAG"];

    public static string Convert(string changelogText)
    {
        var parts = new List<string>();
        foreach (var (title, body) in ParseSections(changelogText))
        {
            var markdown = ToMarkdown(body);
            if (markdown.Length == 0)
                continue;
            parts.Add($"## {title}\n\n{markdown}");
        }
        return string.Join("\n\n", parts);
    }

    public static bool IsBlank(string changelogText) =>
        changelogText.TrimStart(ByteOrderMark).Trim().Length == 0;

    private static List<(string Title, List<string> Body)> ParseSections(string text)
    {
        var lines = SplitLines(text.TrimStart(ByteOrderMark));

        var sections = new List<(string Title, List<string> Body)>();
        var i = 0;
        while (i < lines.Count)
        {
            if (!Divider.IsMatch(lines[i]))
            {
                i++;
                continue;
            }

            i++;
            var titleLines = new List<string>();
            while (i < lines.Count && !Divider.IsMatch(lines[i]))
                titleLines.Add(lines[i++].Trim());
            var title = string.Join(" ", titleLines.Where(t => t.Length > 0)).Trim();
            if (i < lines.Count && Divider.IsMatch(lines[i]))
                i++;

            var body = new List<string>();
            while (i < lines.Count && !Divider.IsMatch(lines[i]))
                body.Add(lines[i++]);
            sections.Add((title, body));
        }

        return sections
            .Where(s => !HeaderKeywords.Any(k => s.Title.ToUpperInvariant().Contains(k, StringComparison.Ordinal)))
            .ToList();
    }

    private static List<string> SplitLines(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    private static string ToMarkdown(List<string> bodyLines)
    {
        var output = new List<string>();
        var pendingParagraph = new List<string>();
        var lastWasBullet = false;

        void FlushParagraph()
        {
            if (pendingParagraph.Count == 0)
                return;
            output.Add(string.Join(" ", pendingParagraph.Select(l => l.Trim())));
            pendingParagraph.Clear();
        }

        foreach (var raw in bodyLines)
        {
            var line = raw.TrimEnd();

            if (line.Length == 0)
            {
                FlushParagraph();
                if (output.Count > 0 && output[^1].Length != 0)
                    output.Add("");
                lastWasBullet = false;
                continue;
            }

            var feature = FeatureMarker.Match(line);
            if (feature.Success)
            {
                FlushParagraph();
                output.Add($"**{feature.Groups[2].Value}**");
                lastWasBullet = false;
                continue;
            }

            var bullet = Bullet.Match(line);
            if (bullet.Success)
            {
                FlushParagraph();
                output.Add($"- {bullet.Groups[1].Value.Trim()}");
                lastWasBullet = true;
                continue;
            }

            if (line.StartsWith("  ", StringComparison.Ordinal))
            {
                if (lastWasBullet && output.Count > 0)
                    output[^1] += " " + line.Trim();
                else
                    pendingParagraph.Add(line);
                continue;
            }

            FlushParagraph();
            output.Add(line);
            lastWasBullet = false;
        }

        FlushParagraph();
        return string.Join("\n", output).Trim();
    }
}
