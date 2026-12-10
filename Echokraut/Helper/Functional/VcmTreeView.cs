using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Echokraut.DataClasses;

namespace Echokraut.Helper.Functional;

/// <summary>
/// Pure logic of the Voice Clip Manager tree: which NPCs it shows, when a pending rebuild is due,
/// and where a header sits in <c>TreeListNode</c>'s scroll walk.
/// </summary>
internal static class VcmTreeView
{
    // Hard-coded in KamiToolKit's TreeListNode (header node height).
    public const float HeaderHeight = 28f;
    public const float ItemSpacing = 2f;

    public static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan RefreshDelay = TimeSpan.FromMilliseconds(500);

    public static List<NpcMapData> Filter(IEnumerable<NpcMapData> source, ClientLanguage language, string? search)
    {
        var filter = search?.Trim() ?? "";
        return source
            .Where(n => n.Language == language
                && (filter.Length == 0 || n.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsDue(DateTimeOffset? pendingSince, DateTimeOffset now, TimeSpan delay)
        => pendingSince is { } since && now - since >= delay;

    /// <summary>
    /// Scrollbar offset that makes <c>TreeListNode.OnScrollUpdate</c> land on header <paramref name="headerIndex"/>.
    /// The walk counts every entry, collapsed or not, while the tree's populate skips collapsed ones, so the
    /// offset is exact only when no header above the target is collapsed.
    /// </summary>
    public static float ScrollOffset(IReadOnlyList<int> entryCounts, int headerIndex, float headerHeight, float itemHeight, float spacing)
    {
        if (entryCounts.Count == 0) return 0f;
        var target = Math.Clamp(headerIndex, 0, entryCounts.Count - 1);
        var offset = 0f;
        for (var i = 0; i < target; i++)
            offset += headerHeight + spacing + entryCounts[i] * (itemHeight + spacing);
        return offset + 1f;
    }

    public static int ClampFirstHeader(int first, int headers)
        => Math.Clamp(first, 0, Math.Max(0, headers - 1));
}
