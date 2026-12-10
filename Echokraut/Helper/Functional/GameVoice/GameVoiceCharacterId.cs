using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Echokraut.Helper.Functional.GameVoice;

/// <summary>
/// Ids of game-voice characters: a slug <c>[a-z0-9-]</c> of the display name (apostrophes dropped,
/// any other non-alphanumeric -> <c>-</c>, collapsed), <c>c-&lt;n&gt;</c> when nothing is left (e.g. a
/// Japanese name), <c>u-</c> in front for user-created characters. Ids are stable once written.
/// </summary>
public static class GameVoiceCharacterId
{
    public const string UserPrefix = "u-";

    /// <summary>Slug of <paramref name="displayName"/>; empty when no ASCII letter or digit is left.</summary>
    public static string Slug(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return string.Empty;
        var sb = new StringBuilder(displayName.Length);
        var pendingDash = false;
        // Diacritics are folded first so an accented letter keeps its base letter instead of a dash.
        foreach (var ch in displayName.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            if (ch is '\'' or '\u2019') continue;
            var lower = char.ToLowerInvariant(ch);
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                if (pendingDash && sb.Length > 0) sb.Append('-');
                pendingDash = false;
                sb.Append(lower);
            }
            else pendingDash = true;
        }
        return sb.ToString();
    }

    /// <summary>Id for a new base character: the slug, <c>-2</c>, <c>-3</c> ... on collision.</summary>
    public static string NewBaseId(string? displayName, IReadOnlyCollection<string> existingIds) =>
        Unique(string.Empty, Slug(displayName), existingIds);

    /// <summary>Id for a new user-created character: <c>u-&lt;slug&gt;</c>, <c>-2</c>, <c>-3</c> ... on collision with base or own ids.</summary>
    public static string NewUserId(string? displayName, IReadOnlyCollection<string> existingIds) =>
        Unique(UserPrefix, Slug(displayName), existingIds);

    private static string Unique(string prefix, string slug, IReadOnlyCollection<string> existingIds)
    {
        ArgumentNullException.ThrowIfNull(existingIds);
        var taken = new HashSet<string>(existingIds, StringComparer.Ordinal);
        if (slug.Length == 0)
        {
            for (var n = 1; ; n++)
                if (!taken.Contains($"{prefix}c-{n}")) return $"{prefix}c-{n}";
        }
        var id = prefix + slug;
        if (!taken.Contains(id)) return id;
        for (var n = 2; ; n++)
            if (!taken.Contains($"{id}-{n}")) return $"{id}-{n}";
    }
}
