using System;
using System.Numerics;
using Echokraut.DataClasses.Database;
using Echokraut.Helper.Functional;
using Echokraut.Localization;
using Echotools.Logging.Enums;
using Echotools.UI.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Enums;
using KamiToolKit.Core.Interfaces;
using KamiToolKit.UI.Nodes;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

/// <summary>
/// What every row of the Voice Clip detail list needs from the window, passed through
/// <c>ListNode.NodeReferenceData</c> because the list creates its rows with <c>new()</c>.
/// <see cref="HasAudio"/> and <see cref="IsGameVoice"/> read the window's per-clip cache, never the DB.
/// </summary>
internal sealed record VoiceClipDetailRowContext(
    Action<VoiceClipEntity> Play,
    Action<VoiceClipEntity> Generate,
    Action<VoiceClipEntity> ShowFullText,
    Func<VoiceClipEntity, bool> HasAudio,
    Func<VoiceClipEntity, bool> IsGameVoice,
    Func<int?> PlayingId,
    Func<bool> LiveGeneration,
    Func<bool> Generating,
    string GameVoiceLabel);

/// <summary>
/// One recycled row of the Voice Clip detail list: play and generate buttons, source, timestamp and one line of
/// the stored clip text (a click on it opens the full text). The list reuses the row for whatever clip scrolls into
/// it, so every handler acts on the current <see cref="ListItemNode{T}.ItemData"/> and <see cref="ApplyState"/>
/// re-derives icons and enabled state from that clip.
/// </summary>
internal sealed class VoiceClipDetailRowNode : ListItemNode<VoiceClipEntity>, IListItemNode
{
    public static float ItemHeight => 30f;

    // Static because ListNode sizes a row before it hands over ReferenceData.
    internal static float SourceWidth { get; set; } = 70f;

    internal const float ButtonSize = 28f;
    internal const float ButtonGap = 2f;
    internal const float PlayColumnWidth = ButtonSize + ButtonGap + ButtonSize;
    internal const float TimestampWidth = 85f;
    internal const float Gap = 4f;

    private const NodeFlags ClickFlags = NodeFlags.RespondToMouse | NodeFlags.HasCollision | NodeFlags.EmitsEvents;

    private static readonly Vector3 NormalTint = new(1f, 1f, 1f);
    private static readonly Vector3 HoverTint = new(1.4f, 1.4f, 1.4f);

    private readonly DynamicIconButtonNode playButton;
    private readonly DynamicIconButtonNode generateButton;
    private readonly TextNode sourceLabel;
    private readonly TextNode timestampLabel;
    private readonly TextNode textLabel;

    private (int ClipId, bool PlayEnabled, bool GenerateEnabled)? appliedEnabled;
    private (int ClipId, bool HasAudio, bool IsGameVoice)? appliedText;

    internal static float TextWidth(float rowWidth)
        => Math.Max(80f, rowWidth - PlayColumnWidth - SourceWidth - TimestampWidth - 3 * Gap);

    public VoiceClipDetailRowNode()
    {
        DisableInteractions();

        playButton = IconButton(OnPlay);
        playButton.AttachNode(this);
        generateButton = IconButton(OnGenerate);
        generateButton.AttachNode(this);

        sourceLabel = RowLabel(SourceWidth);
        sourceLabel.AttachNode(this);
        timestampLabel = RowLabel(TimestampWidth);
        timestampLabel.AttachNode(this);

        textLabel = RowLabel(80f);
        textLabel.TextColor = LabelColor;
        textLabel.AddTextFlags(TextFlags.Ellipsis);
        textLabel.AddNodeFlags(ClickFlags);
        textLabel.AddEvent(AtkEventType.MouseClick, OnShowFullText);
        textLabel.TextTooltip = Loc.S("Click for the full text");
        textLabel.AttachNode(this);
    }

    protected override void SetNodeData(VoiceClipEntity itemData)
    {
        sourceLabel.String = ((TextSource)itemData.TextSource).ToString();
        timestampLabel.String = itemData.Timestamp.ToLocalTime().ToString("MM/dd HH:mm");
        appliedText = null;
        ApplyText(itemData);
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        playButton.Position = new Vector2(0, 1);
        generateButton.Position = new Vector2(ButtonSize + ButtonGap, 1);
        var x = PlayColumnWidth + Gap;
        sourceLabel.Size = new Vector2(SourceWidth, 18);
        sourceLabel.Position = new Vector2(x, 6);
        x += SourceWidth + Gap;
        timestampLabel.Position = new Vector2(x, 6);
        x += TimestampWidth + Gap;
        textLabel.Size = new Vector2(TextWidth(Width), 18);
        textLabel.Position = new Vector2(x, 6);
    }

    /// <summary>
    /// Text, icons, tooltips and enabled state for the row's current clip. Flags are written only when the clip or
    /// its enabled state changed; returns true then, so the window refreshes the addon's collision list.
    /// </summary>
    public bool ApplyState()
    {
        if (ItemData is not { } clip || ReferenceData is not VoiceClipDetailRowContext context) return false;

        ApplyText(clip);

        var hasAudio = context.HasAudio(clip);
        var isPlaying = context.PlayingId() == clip.Id;
        var (playIcon, generateIcon, playTooltip, generateTooltip) = ClipRowView.Buttons(hasAudio, isPlaying);
        playButton.Icon = playIcon;
        playButton.Tooltip = Loc.S(playTooltip);
        generateButton.Icon = generateIcon;
        generateButton.Tooltip = Loc.S(generateTooltip);

        var liveGeneration = context.LiveGeneration();
        var generating = context.Generating();
        var enabled = (clip.Id,
            ClipRowView.CanPlay(hasAudio, isPlaying, liveGeneration, generating),
            ClipRowView.CanGenerate(liveGeneration, generating));
        if (appliedEnabled == enabled) return false;
        appliedEnabled = enabled;
        // ApplyEnabled, not IsEnabled: the click is a raw MouseClick on the ImageNode (Windows/CLAUDE.md).
        playButton.ApplyEnabled(enabled.Item2);
        generateButton.ApplyEnabled(enabled.Item3);
        return true;
    }

    private void ApplyText(VoiceClipEntity clip)
    {
        if (ReferenceData is not VoiceClipDetailRowContext context)
        {
            textLabel.String = OneLineText.Of(clip.OriginalText);
            return;
        }
        var state = (clip.Id, context.HasAudio(clip), context.IsGameVoice(clip));
        if (appliedText == state) return;
        appliedText = state;
        textLabel.String = OneLineText.Of(ClipRowView.Text(clip.OriginalText, state.Item2, state.Item3, context.GameVoiceLabel));
    }

    private void OnPlay()
    {
        if (ItemData is not { } clip || ReferenceData is not VoiceClipDetailRowContext context) return;
        context.Play(clip);
    }

    private void OnGenerate()
    {
        if (ItemData is not { } clip || ReferenceData is not VoiceClipDetailRowContext context) return;
        context.Generate(clip);
    }

    private void OnShowFullText()
    {
        if (ItemData is not { } clip || ReferenceData is not VoiceClipDetailRowContext context) return;
        context.ShowFullText(clip);
    }

    private static DynamicIconButtonNode IconButton(Action onClick)
    {
        var button = new DynamicIconButtonNode { Size = new Vector2(ButtonSize, ButtonSize), Icon = CircleButtonIcon.Volume };
        button.ImageNode.MultiplyColor = NormalTint;
        // The Tooltip setter's own MouseOver sits on the component, which never gets events here.
        button.ImageNode.AddEvent(AtkEventType.MouseOver, () =>
        {
            button.ImageNode.MultiplyColor = HoverTint;
            button.ShowTooltip();
        });
        button.ImageNode.AddEvent(AtkEventType.MouseOut, () =>
        {
            button.ImageNode.MultiplyColor = NormalTint;
            button.HideTooltip();
        });
        button.OnClick = onClick;
        return button;
    }

    private static TextNode RowLabel(float width) => new()
    {
        Size = new Vector2(width, 18),
        FontType = FontType.Axis,
        FontSize = 12,
    };
}
