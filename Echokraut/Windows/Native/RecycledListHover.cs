using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.UI;
using KamiToolKit.Core.Interfaces;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.Layout;

namespace Echokraut.Windows.Native;

/// <summary>
/// Hover background for the rows of a recycled list. <c>DisableInteractions()</c> removes a row's own
/// MouseOver/MouseOut, and a row recycled by a wheel scroll keeps a stale native hover until the mouse moves,
/// so the window sets <c>IsHovered</c> from the cursor and the game's collision test (HUD scale included) each frame.
/// Never <c>ListNode.Update()</c> for this: it repopulates every row.
/// </summary>
internal static unsafe class RecycledListHover
{
    public static void Update<T, TU>(ListNode<T, TU>? list)
        where TU : ListItemNode<T>, IListItemNode, new()
    {
        if (list is not { IsVisible: true }) return;
        var input = UIInputData.Instance();
        if (input == null) return;
        var cursor = new Vector2(input->CursorInputs.PositionX, input->CursorInputs.PositionY);
        foreach (var row in list.OptionNodes)
            row.IsHovered = list.IsVisible && row.IsVisible && row.ItemData != null && row.CheckCollision(cursor);
    }
}
