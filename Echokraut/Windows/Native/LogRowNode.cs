using System;
using System.Numerics;
using Echokraut.Helper.Functional;
using Echotools.Logging.DataClasses;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Interfaces;
using KamiToolKit.UI.Nodes;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

/// <summary>
/// One recycled row of the Logs list: timestamp, method, first line of the message, event id. The row keeps its own
/// click (the list opens the full entry through <c>OnOptionSelected</c>); it has no interactive children.
/// </summary>
internal sealed class LogRowNode : ListItemNode<LogMessage>, IListItemNode
{
    public static float ItemHeight => 18f;

    internal const float TimestampWidth = 85f;
    internal const float MethodWidth = 120f;
    internal const float IdWidth = 40f;
    internal const float Gap = 4f;
    private const int RowFontSize = 11;

    private readonly TextNode timeLabel;
    private readonly TextNode methodLabel;
    private readonly TextNode messageLabel;
    private readonly TextNode idLabel;

    internal static float MessageWidth(float rowWidth)
        => Math.Max(0f, rowWidth - TimestampWidth - MethodWidth - IdWidth - 3 * Gap);

    public LogRowNode()
    {
        timeLabel = Cell(TimestampWidth);
        methodLabel = Cell(MethodWidth);
        messageLabel = Cell(0f);
        idLabel = Cell(IdWidth);
    }

    private TextNode Cell(float width)
    {
        var node = Label("", width);
        node.FontSize = RowFontSize;
        node.AddTextFlags(TextFlags.Ellipsis);
        node.AttachNode(this);
        return node;
    }

    protected override void SetNodeData(LogMessage itemData)
    {
        timeLabel.String = LogListView.Time(itemData);
        methodLabel.String = LogListView.Title(itemData);
        messageLabel.String = OneLineText.Of(itemData.Message);
        idLabel.String = LogListView.Id(itemData);

        var color = itemData.Color != Vector4.Zero ? itemData.Color : LabelColor;
        timeLabel.TextColor = color;
        methodLabel.TextColor = color;
        messageLabel.TextColor = color;
        idLabel.TextColor = color;
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        var x = 0f;
        timeLabel.Position = new Vector2(x, 0);
        timeLabel.Size = new Vector2(TimestampWidth, ItemHeight);
        x += TimestampWidth + Gap;
        methodLabel.Position = new Vector2(x, 0);
        methodLabel.Size = new Vector2(MethodWidth, ItemHeight);
        x += MethodWidth + Gap;
        var messageWidth = MessageWidth(Width);
        messageLabel.Position = new Vector2(x, 0);
        messageLabel.Size = new Vector2(messageWidth, ItemHeight);
        x += messageWidth + Gap;
        idLabel.Position = new Vector2(x, 0);
        idLabel.Size = new Vector2(IdWidth, ItemHeight);
    }
}
