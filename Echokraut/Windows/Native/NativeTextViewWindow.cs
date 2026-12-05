using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Echokraut.Helper.Functional;
using Echokraut.Localization;
using Echotools.UI.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit;
using KamiToolKit.Core.Enums;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

/// <summary>
/// Read-only popup with the full text of a row that a recycled list shows as one truncated line (a log entry,
/// a clip text). One instance, owned by <c>NativeWindowManager</c>; opened only through <see cref="Show"/>.
/// </summary>
public sealed unsafe class NativeTextViewWindow : NativeAddon, E2eUi.IE2eVerbatimTexts
{
    // At the body width (~570 px, font 12) 400 characters wrap to roughly 6 lines, far below the ~500 px at which
    // ATK stops rendering a single MultiLine TextNode.
    internal const int ChunkChars = 400;

    private const float TitleHeight = 22f;
    private const float ButtonHeight = 28f;
    private const float Gap = 6f;
    private const float EmptyLineHeight = 12f;

    private string _title = "";
    private string _text = "";
    private bool _pendingShow;
    private bool _closeRequested;

    private TextNode? _titleNode;
    private ScrollingListNode? _body;
    private float _bodyTextWidth;
    private readonly List<TextNode> _bodyNodes = new();

    /// <summary>
    /// Shows <paramref name="text"/> under <paramref name="title"/>. Called from inside a row's mouse handler, so it
    /// never touches nodes: a closed popup builds its body in <c>OnSetup</c>, an open one in its next <c>OnUpdate</c>.
    /// </summary>
    public void Show(string title, string text)
    {
        _title = title;
        _text = text;
        if (IsOpen) _pendingShow = true;
        else Open();
    }

    IReadOnlySet<nint> E2eUi.IE2eVerbatimTexts.VerbatimRoots()
    {
        var roots = _bodyNodes.Select(n => (nint)(AtkResNode*)n).ToHashSet();
        if (_titleNode != null) roots.Add((nint)(AtkResNode*)_titleNode);
        return roots;
    }

    protected override void OnSetup(AtkUnitBase* addon, Span<AtkValue> atkValueSpan)
    {
        _pendingShow = false;
        _closeRequested = false;
        _bodyNodes.Clear();

        var pos = ContentStartPosition;
        var size = ContentSize;

        _titleNode = new TextNode
        {
            Position = pos,
            Size = new Vector2(size.X, TitleHeight),
            FontType = FontType.Axis,
            FontSize = 14,
            TextColor = LabelColor,
        };
        _titleNode.AddTextFlags(TextFlags.Ellipsis);
        AddNode(_titleNode);

        var bodyY = pos.Y + TitleHeight + Gap;
        _body = new ScrollingListNode
        {
            Position = new Vector2(pos.X, bodyY),
            Size = new Vector2(size.X, pos.Y + size.Y - ButtonHeight - Gap - bodyY),
            FitWidth = true,
            ItemSpacing = 2,
        };
        // ScrollingListNode reserves 16 px for its scrollbar.
        _bodyTextWidth = size.X - 16;
        AddNode(_body);

        var close = Button(Loc.S("Close"), 120, () => _closeRequested = true);
        close.Position = new Vector2(pos.X + (size.X - close.Size.X) / 2, pos.Y + size.Y - ButtonHeight);
        AddNode(close);

        FillBody();
    }

    protected override void OnUpdate(AtkUnitBase* addon)
    {
        // Close is deferred: closing an addon from inside its own button handler is the dispose-during-event pattern.
        if (_closeRequested)
        {
            _closeRequested = false;
            Close();
            return;
        }

        if (!_pendingShow) return;
        _pendingShow = false;
        FillBody();
    }

    private void FillBody()
    {
        if (_titleNode == null || _body == null) return;
        _titleNode.String = _title;

        _body.Clear();
        _bodyNodes.Clear();
        foreach (var chunk in TextViewChunks.Split(_text, ChunkChars))
        {
            var node = new TextNode
            {
                Size = new Vector2(_bodyTextWidth, EmptyLineHeight),
                FontType = FontType.Axis,
                FontSize = 12,
                TextColor = LabelColor,
            };
            node.AddTextFlags(TextFlags.WordWrap | TextFlags.MultiLine);
            node.String = chunk;
            if (chunk.Length > 0)
                node.Size = new Vector2(_bodyTextWidth, node.GetTextDrawSize(false).Y + 4);
            _body.AddNode(node);
            _bodyNodes.Add(node);
        }
        _body.ScrollPosition = 0;
        // Without it the scrollbar does not know the content height and scrolling does nothing.
        _body.RecalculateLayout();
    }
}
