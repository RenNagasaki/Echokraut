using System;

namespace Echokraut.Helper.Functional;

/// <summary>Row arithmetic shared by every recycled <c>ListNode</c> (scroll clamp, rows that fit).</summary>
internal static class RecycledListMath
{
    /// <summary>First visible row kept within <c>[0, total - capacity]</c>, so the last page stays full.</summary>
    public static int ClampFirstRow(int first, int total, int capacity)
        => Math.Clamp(first, 0, Math.Max(0, total - capacity));

    /// <summary>Rows a list of <paramref name="listHeight"/> shows, the way <c>ListNode</c> counts its row views.</summary>
    public static int Capacity(float listHeight, float itemHeight, float spacing)
    {
        var step = itemHeight + spacing;
        return step <= 0 ? 0 : Math.Max(0, (int)(listHeight / step));
    }
}
