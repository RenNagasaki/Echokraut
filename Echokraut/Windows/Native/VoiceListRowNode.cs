using System;
using System.Numerics;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Localization;
using KamiToolKit.Core.Interfaces;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

/// <summary>
/// What every row of the Voices list needs from the window, passed through
/// <c>ListNode.NodeReferenceData</c> because the list creates its rows with <c>new()</c>.
/// </summary>
internal sealed record VoiceListRowContext(
    string NarratorKey,
    string NarratorText,
    Action Save,
    Action<EchokrautVoice> Configure);

/// <summary>
/// One recycled row of the Voices list: enabled checkbox, name (with the narrator mark), read-only note,
/// volume slider and a Configure button. The list reuses the row for whatever voice scrolls into it, so
/// every handler acts on the current <see cref="ListItemNode{T}.ItemData"/>, never on a captured voice.
/// </summary>
internal sealed class VoiceListRowNode : ListItemNode<EchokrautVoice>, IListItemNode
{
    public static float ItemHeight => 28f;

    // Static because ListNode sizes a row before it hands over ReferenceData.
    internal static float ConfigureWidth { get; set; } = 80f;

    internal const float EnabledWidth = 30f;
    internal const float NameWidth = 200f;
    internal const float NoteWidth = 300f;
    internal const float Gap = 4f;

    private readonly CheckboxNode enabledCheck;
    private readonly TextNode nameLabel;
    private readonly TextNode noteLabel;
    private readonly SliderNode volumeSlider;
    private readonly TextButtonNode configureButton;

    internal static float VolumeWidth(float rowWidth)
        => Math.Max(0f, rowWidth - EnabledWidth - NameWidth - NoteWidth - ConfigureWidth - 4 * Gap);

    public VoiceListRowNode()
    {
        DisableInteractions();

        enabledCheck = new CheckboxNode { Size = new Vector2(EnabledWidth, 24), String = "   " };
        enabledCheck.AttachNode(this);

        nameLabel = Label("", NameWidth);
        nameLabel.AttachNode(this);

        noteLabel = Label("", NoteWidth);
        noteLabel.AttachNode(this);

        // Range before the handler: its setter re-sets Value, which would fire OnValueUpdate.
        volumeSlider = new SliderNode { Size = new Vector2(100, 20), Range = 0..VoiceListView.SliderMax };
        volumeSlider.AttachNode(this);

        configureButton = Button(Loc.S("Configure"), ConfigureWidth, OnConfigure);
        configureButton.AttachNode(this);

        enabledCheck.OnChecked = OnEnabledChanged;
        volumeSlider.OnValueUpdate = OnVolumeChanged;
    }

    protected override void SetNodeData(EchokrautVoice itemData)
    {
        var context = ReferenceData as VoiceListRowContext;
        nameLabel.String = context == null
            ? itemData.VoiceName
            : VoiceListView.Label(itemData, context.NarratorKey, context.NarratorText);
        noteLabel.String = itemData.Note ?? "";
        enabledCheck.SetValueSilent(itemData.IsEnabled);
        volumeSlider.SetValueSilent(VoiceListView.ToSlider(itemData.Volume));
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        var x = 0f;
        enabledCheck.Position = new Vector2(x, 2);
        x += EnabledWidth + Gap;
        nameLabel.Position = new Vector2(x, 5);
        x += NameWidth + Gap;
        noteLabel.Position = new Vector2(x, 5);
        x += NoteWidth + Gap;
        volumeSlider.Position = new Vector2(x, 4);
        volumeSlider.Size = new Vector2(VolumeWidth(Width), 20);
        configureButton.Size = new Vector2(ConfigureWidth, 24);
        configureButton.Position = new Vector2(Math.Max(x, Width - ConfigureWidth), 2);
    }

    private void OnEnabledChanged(bool enabled)
    {
        if (ItemData is not { } voice || ReferenceData is not VoiceListRowContext context) return;
        voice.IsEnabled = enabled;
        context.Save();
    }

    private void OnVolumeChanged(int value)
    {
        if (ItemData is not { } voice || ReferenceData is not VoiceListRowContext context) return;
        voice.Volume = VoiceListView.FromSlider(value);
        context.Save();
    }

    private void OnConfigure()
    {
        if (ItemData is not { } voice || ReferenceData is not VoiceListRowContext context) return;
        context.Configure(voice);
    }
}
