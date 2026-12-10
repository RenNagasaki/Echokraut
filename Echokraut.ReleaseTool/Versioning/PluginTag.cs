using System.Text.RegularExpressions;

namespace Echokraut.ReleaseTool.Versioning;

internal static class PluginTag
{
    // [0-9] instead of \d: .NET's \d also matches non-ASCII Unicode digits.
    private static readonly Regex Pattern = new(@"^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant);

    public static bool IsPluginTag(string? text) =>
        text != null && Pattern.IsMatch(text) && Version.TryParse(text, out _);

    public static Version Parse(string tag)
    {
        if (!IsPluginTag(tag))
            throw new ReleaseToolException($"'{Printable(tag)}' is not a plugin tag (expected four numbers like 0.20.1.0)");
        return Version.Parse(tag);
    }

    public static Version ParseVersion(string? text, string what)
    {
        if (text == null || !Version.TryParse(text, out var version))
            throw new ReleaseToolException($"{what} '{Printable(text ?? "")}' is not a version");
        return version;
    }

    public static string Printable(string text) =>
        text.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
}
