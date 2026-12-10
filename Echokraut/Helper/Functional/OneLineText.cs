namespace Echokraut.Helper.Functional;

/// <summary>
/// The one line a recycled list row shows for a possibly multi-line text: the first line, marked with
/// <c> ...</c> when more text follows. The node cuts it at its width (<c>TextFlags.Ellipsis</c>).
/// </summary>
internal static class OneLineText
{
    private const string More = " ...";

    public static string Of(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var first = FirstLine(text, out _).TrimEnd();
        if (!IsCut(text)) return first;
        return first.Length == 0 ? More.TrimStart() : first + More;
    }

    /// <summary>True when non-blank text follows the first line break.</summary>
    public static bool IsCut(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        FirstLine(text, out var rest);
        return !string.IsNullOrWhiteSpace(rest);
    }

    private static string FirstLine(string text, out string rest)
    {
        var index = text.IndexOfAny(['\r', '\n']);
        if (index < 0)
        {
            rest = "";
            return text;
        }
        rest = text[(index + 1)..];
        return text[..index];
    }
}
