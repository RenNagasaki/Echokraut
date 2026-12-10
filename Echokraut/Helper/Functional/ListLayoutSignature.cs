using System;
using System.Collections.Generic;

namespace Echokraut.Helper.Functional;

/// <summary>
/// What a vertical list's layout depends on: which children are visible and how tall they are. KamiToolKit's
/// <c>VerticalListNode</c> places only the visible children, so a child shown or resized after the last re-flow keeps
/// a stale Y and overlaps its neighbours until the list is re-flowed.
/// </summary>
public static class ListLayoutSignature
{
    public static int Of(IEnumerable<(bool Visible, float Height)> children)
    {
        var hash = new HashCode();
        foreach (var (visible, height) in children)
        {
            hash.Add(visible);
            if (visible) hash.Add(height);
        }
        return hash.ToHashCode();
    }
}
