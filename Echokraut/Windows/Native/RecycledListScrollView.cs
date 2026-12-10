using System;
using System.Linq;
using Echokraut.Helper.Functional;
using Echokraut.Windows.E2eUi;
using KamiToolKit.Core.Interfaces;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.Layout;

namespace Echokraut.Windows.Native;

/// <summary>
/// A recycled <c>ListNode</c> as the E2E stage <c>ui</c> reads and scrolls it, and the scroll every list build ends
/// with. Reads the list through <paramref name="list"/> on every call, because <c>OnSetup</c> replaces it on each open.
/// </summary>
internal sealed class RecycledListScrollView<T, TU>(Func<ListNode<T, TU>?> list) : IListScrollView
    where T : class
    where TU : ListItemNode<T>, IListItemNode, new()
{
    public int Total => list()?.Options.Count ?? 0;

    public int FirstVisible
    {
        get
        {
            if (list() is not { } current) return -1;
            var node = current.OptionNodes.FirstOrDefault(n => n.IsVisible && n.ItemData != null);
            if (node == null) return -1;
            var options = current.Options;
            // By reference: Equals of an item type may ignore case (EchokrautVoice) and match the wrong row.
            for (var i = 0; i < options.Count; i++)
                if (ReferenceEquals(options[i], node.ItemData)) return i;
            return -1;
        }
    }

    public int VisibleRows => list()?.OptionNodes.Count(n => n.IsVisible && n.ItemData != null) ?? 0;

    /// <summary>
    /// Scrolls through the scrollbar path: the list's own scroll handler repopulates the rows and refreshes the
    /// addon's collision list, which the <c>Options</c> setter does not.
    /// </summary>
    public void ScrollTo(int firstRow)
    {
        if (list() is not { } current) return;
        var step = TU.ItemHeight + current.ItemSpacing;
        var capacity = RecycledListMath.Capacity(current.Height, TU.ItemHeight, current.ItemSpacing);
        var clamped = RecycledListMath.ClampFirstRow(firstRow, current.Options.Count, capacity);
        var bar = current.ScrollBarNode;
        bar.ScrollPosition = clamped * step;
        bar.OnScrollChanged?.Invoke((int)bar.ScrollPosition);
    }
}
