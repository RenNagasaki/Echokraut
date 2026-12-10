using System;
using System.Numerics;
using Echokraut.Windows.E2eUi;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Interfaces;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;
using KamiToolKit.UI.Nodes.Layout;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

/// <summary>
/// One entry of a game-voice character list (characters, items, pick lists): a main text, a second column and up to two
/// button labels (null = no button). <see cref="Tag"/> carries what the window's handler acts on.
/// </summary>
internal sealed record GameVoiceListRow(string Text, string Detail, string? Action1 = null, string? Action2 = null, object? Tag = null);

/// <summary>
/// What every row needs from its window, passed through <c>ListNode.NodeReferenceData</c>: the button handler (row, 1 or 2)
/// and an optional click on the main text.
/// </summary>
internal sealed record GameVoiceRowContext(Action<GameVoiceListRow, int> OnAction, Action<GameVoiceListRow>? OnTextClick = null);

/// <summary>
/// Recycled row of the game-voice character windows: main text, second column, buttons on the right. Every handler reads
/// <see cref="ListItemNode{T}.ItemData"/> at click time. The layout depends only on the row width and the button count of
/// the subclass, never on <c>ReferenceData</c> (the list sizes a row before it hands that over).
/// </summary>
internal abstract class GameVoiceRowNodeBase : ListItemNode<GameVoiceListRow>
{
    internal const float RowHeight = 26f;
    internal const float ButtonWidth = 96f;
    internal const float Gap = 4f;
    private const NodeFlags ClickFlags = NodeFlags.RespondToMouse | NodeFlags.HasCollision | NodeFlags.EmitsEvents;

    private readonly int buttonCount;
    private readonly TextNode textLabel;
    private readonly TextNode detailLabel;
    private readonly TextButtonNode?[] buttons = new TextButtonNode?[2];
    private readonly string?[] appliedLabels = new string?[2];

    protected GameVoiceRowNodeBase(int buttonCount)
    {
        this.buttonCount = buttonCount;
        DisableInteractions();

        textLabel = Label("", 100);
        textLabel.AddTextFlags(TextFlags.Ellipsis);
        textLabel.AddNodeFlags(ClickFlags);
        textLabel.AddEvent(AtkEventType.MouseClick, OnTextClick);
        textLabel.AttachNode(this);

        detailLabel = Label("", 100);
        detailLabel.AddTextFlags(TextFlags.Ellipsis);
        detailLabel.AttachNode(this);

        for (var i = 0; i < buttonCount; i++)
        {
            var index = i + 1;
            var button = new TextButtonNode { Size = new Vector2(ButtonWidth, 24), String = "" };
            button.OnClick = () => OnButton(index);
            button.AttachNode(this);
            buttons[i] = button;
        }
    }

    protected override void SetNodeData(GameVoiceListRow itemData)
    {
        textLabel.String = itemData.Text;
        detailLabel.String = itemData.Detail;
        ApplyButton(0, itemData.Action1);
        ApplyButton(1, itemData.Action2);
    }

    private void ApplyButton(int i, string? label)
    {
        if (buttons[i] is not { } button || appliedLabels[i] == label && button.IsVisible == (label != null)) return;
        appliedLabels[i] = label;
        button.IsVisible = label != null;
        if (label != null) button.String = label;
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        var buttonsWidth = buttonCount * (ButtonWidth + Gap);
        var textWidth = Math.Max(60f, (Width - buttonsWidth) * 0.38f);
        var detailWidth = Math.Max(40f, Width - buttonsWidth - textWidth - Gap);
        textLabel.Size = new Vector2(textWidth, 18);
        textLabel.Position = new Vector2(0, 4);
        detailLabel.Size = new Vector2(detailWidth, 18);
        detailLabel.Position = new Vector2(textWidth + Gap, 4);
        var x = Width - buttonsWidth + Gap;
        for (var i = 0; i < buttonCount; i++)
        {
            if (buttons[i] is not { } button) continue;
            button.Position = new Vector2(x + i * (ButtonWidth + Gap), 1);
        }
    }

    private void OnButton(int index)
    {
        if (ItemData is not { } row || ReferenceData is not GameVoiceRowContext context) return;
        context.OnAction(row, index);
    }

    private void OnTextClick()
    {
        if (ItemData is not { } row || ReferenceData is not GameVoiceRowContext { OnTextClick: { } click }) return;
        click(row);
    }
}

/// <summary>Row with one button.</summary>
internal sealed class GameVoiceRowNode1 : GameVoiceRowNodeBase, IListItemNode
{
    public static float ItemHeight => RowHeight;
    public GameVoiceRowNode1() : base(1) { }
}

/// <summary>Row with two buttons (token pick list: assign, no game voice).</summary>
internal sealed class GameVoiceRowNode2 : GameVoiceRowNodeBase, IListItemNode
{
    public static float ItemHeight => RowHeight;
    public GameVoiceRowNode2() : base(2) { }
}

/// <summary>
/// A recycled list of <see cref="GameVoiceListRow"/> with its E2E scroll view, built the same way everywhere
/// (<c>docs/claude/windows/recycled-lists.md</c>): initializer before size, placeholder, refresh keeps the clamped
/// first row, a new filter goes to the top, every build ends with the scrollbar path.
/// </summary>
internal sealed class GameVoiceRowList<TU> where TU : GameVoiceRowNodeBase, IListItemNode, new()
{
    public ListNode<GameVoiceListRow, TU>? Node { get; private set; }
    public RecycledListScrollView<GameVoiceListRow, TU> View { get; }

    public GameVoiceRowList() => View = new RecycledListScrollView<GameVoiceListRow, TU>(() => Node);

    public ListNode<GameVoiceListRow, TU> Build(Vector2 position, Vector2 size, GameVoiceRowContext context, string placeholder)
    {
        Node = new ListNode<GameVoiceListRow, TU>
        {
            EnableSelection = false,
            AutoResetScroll = false,
            ItemSpacing = 0,
            NodeReferenceData = context,
            PlaceholderStringTextId = 0,
            PlaceholderString = placeholder,
            Size = size,
            Position = position,
        };
        return Node;
    }

    /// <summary>Sets the rows; <paramref name="toTop"/> for a new filter or a new subject, else the first row stays (clamped).</summary>
    public void SetRows(System.Collections.Generic.List<GameVoiceListRow> rows, bool toTop, string? placeholder = null)
    {
        if (Node == null) return;
        if (placeholder != null) Node.PlaceholderString = placeholder;
        // Read before Options: after a shrink no row is visible any more and this would be -1.
        var first = View.FirstVisible;
        Node.Options = rows;
        View.ScrollTo(toTop || first < 0 ? 0 : first);
    }

    /// <summary>Hide/show with the collision fix: a hidden ListNode keeps <c>HasCollision</c> and swallows clicks below it.</summary>
    public bool SetVisible(bool visible)
    {
        if (Node == null || Node.IsVisible == visible) return false;
        Node.IsVisible = visible;
        if (visible) Node.AddNodeFlags(NodeFlags.HasCollision);
        else Node.RemoveNodeFlags(NodeFlags.HasCollision);
        return true;
    }

    public void Hover() => RecycledListHover.Update(Node);

    /// <summary>The first visible row, for an E2E step that opens it.</summary>
    public GameVoiceListRow? FirstVisibleRow()
    {
        var index = View.FirstVisible;
        var options = Node?.Options;
        return options != null && index >= 0 && index < options.Count ? options[index] : null;
    }

    public IListScrollView ScrollView => View;
}
