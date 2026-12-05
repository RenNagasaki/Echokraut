using System;
using System.Numerics;
using Echokraut.DataClasses;
using Echokraut.Localization;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Interfaces;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

/// <summary>
/// What every row of the Phonetics list needs from the window, passed through
/// <c>ListNode.NodeReferenceData</c> because the list creates its rows with <c>new()</c>.
/// </summary>
internal sealed record PhoneticsRowContext(Action<PhoneticCorrection> Delete);

/// <summary>
/// One recycled row of the Phonetics list: original, corrected and a Delete button. The list reuses the row
/// for whatever correction scrolls into it, so Delete acts on the current <see cref="ListItemNode{T}.ItemData"/>.
/// </summary>
internal sealed class PhoneticsRowNode : ListItemNode<PhoneticCorrection>, IListItemNode
{
    public static float ItemHeight => 28f;

    // Static because ListNode sizes a row before it hands over ReferenceData.
    internal static float FieldWidth { get; set; } = 200f;
    internal static float ButtonPadLeft { get; set; }

    internal const float Gap = 4f;

    private readonly TextNode originalLabel;
    private readonly TextNode correctedLabel;
    private readonly TextButtonNode deleteButton;

    public PhoneticsRowNode()
    {
        DisableInteractions();

        originalLabel = Label("", FieldWidth);
        originalLabel.AddTextFlags(TextFlags.Ellipsis);
        originalLabel.AttachNode(this);

        correctedLabel = Label("", FieldWidth);
        correctedLabel.AddTextFlags(TextFlags.Ellipsis);
        correctedLabel.AttachNode(this);

        deleteButton = Button(Loc.S("Delete"), 60, OnDelete);
        deleteButton.AttachNode(this);
    }

    protected override void SetNodeData(PhoneticCorrection itemData)
    {
        originalLabel.String = itemData.OriginalText;
        correctedLabel.String = itemData.CorrectedText;
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        originalLabel.Size = new Vector2(FieldWidth, 18);
        originalLabel.Position = new Vector2(0, 5);
        correctedLabel.Size = new Vector2(FieldWidth, 18);
        correctedLabel.Position = new Vector2(FieldWidth + Gap, 5);
        var buttonX = 2 * (FieldWidth + Gap) + ButtonPadLeft;
        deleteButton.Position = new Vector2(Math.Max(0f, Math.Min(buttonX, Width - deleteButton.Width)), 2);
    }

    private void OnDelete()
    {
        if (ItemData is not { } correction || ReferenceData is not PhoneticsRowContext context) return;
        context.Delete(correction);
    }
}
