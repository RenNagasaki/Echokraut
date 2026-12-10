using System.Collections.Generic;
using Echokraut.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace Echokraut.Windows.E2eUi;

/// <summary>
/// Reads the texts a window really shows, straight from its ATK node tree (read-only, framework thread):
/// every text node whose own and every ancestor's visibility flag is set, components included. Used by the
/// E2E stage <c>ui</c> for section visibility, truncation and untranslated texts. Texts below one of the
/// <c>verbatimRoots</c> come out with <see cref="OwnedWindowText.Verbatim"/> set.
/// </summary>
internal static unsafe class AtkTextCollector
{
    private const int MaxNodes = 20000;

    internal static List<OwnedWindowText> Collect(AtkUnitBase* addon, IReadOnlySet<nint> verbatimRoots)
    {
        var texts = new List<OwnedWindowText>();
        if (addon == null || addon->RootNode == null) return texts;
        var walk = new WalkState(texts, new HashSet<nint>(), addon->Scale > 0 ? addon->Scale : 1f, verbatimRoots);
        Walk(addon->RootNode, walk, null, false);
        return texts;
    }

    private sealed record WalkState(List<OwnedWindowText> Texts, HashSet<nint> Seen, float Scale, IReadOnlySet<nint> VerbatimRoots);

    /// <param name="clip">The area the node's parent chain shows (intersection of every clipping ancestor); null = none.</param>
    private static void Walk(AtkResNode* node, WalkState walk, ProbeRect? clip, bool verbatim)
    {
        if (node == null || walk.Seen.Count >= MaxNodes || !walk.Seen.Add((nint)node)) return;
        if (!node->IsVisible()) return;
        verbatim |= walk.VerbatimRoots.Contains((nint)node);

        if (node->Type == NodeType.Text)
            Add((AtkTextNode*)node, walk, clip, verbatim);

        // A clipping node limits only what lies below it, never its siblings.
        var childClip = (node->NodeFlags & NodeFlags.Clip) != 0
            ? ProbeGeometry.Intersect(clip, ProbeGeometry.NodeRect(node->ScreenX, node->ScreenY, node->Width, node->Height, walk.Scale))
            : clip;

        // KamiToolKit attaches a component's children as SIBLINGS of the component's root node (its collision
        // node, NodeBase.Linking: AsLastChild → AfterAllSiblings of UldManager.RootNode), so the whole sibling
        // chain of that root is the component's content — walking only below the root missed every
        // ScrollingListNode's items (run 20261125-175241).
        if ((ushort)node->Type >= 1000)
        {
            var component = ((AtkComponentNode*)node)->Component;
            if (component != null) WalkChain(component->UldManager.RootNode, walk, childClip, verbatim);
        }

        WalkChain(node->ChildNode, walk, childClip, verbatim);
    }

    /// <summary><paramref name="start"/> and every sibling in both directions (the seen set stops loops and double counts).</summary>
    private static void WalkChain(AtkResNode* start, WalkState walk, ProbeRect? clip, bool verbatim)
    {
        for (var n = start; n != null; n = n->PrevSiblingNode) Walk(n, walk, clip, verbatim);
        if (start != null)
            for (var n = start->NextSiblingNode; n != null; n = n->NextSiblingNode) Walk(n, walk, clip, verbatim);
    }

    private static void Add(AtkTextNode* node, WalkState walk, ProbeRect? clip, bool verbatim)
    {
        var text = new ReadOnlySeString(node->GetText().AsSpan()).ExtractText().Trim();
        if (text.Length == 0) return;
        ushort w = 0, h = 0;
        node->GetTextDrawSize(&w, &h, considerScale: false);
        var wraps = (node->TextFlags & (TextFlags.WordWrap | TextFlags.MultiLine)) != 0;
        var res = &node->AtkResNode;
        var item = ProbeGeometry.Text(text, res->ScreenX, res->ScreenY, res->Width, res->Height, w, h, wraps, walk.Scale, clip);
        walk.Texts.Add(verbatim ? item with { Verbatim = true } : item);
    }
}
