using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Echokraut.Services;

namespace Echokraut.Tests.SelfTest.E2e;

/// <summary>The window manager's side: windows that open, close, move, show texts and run steps.</summary>
internal sealed class FakeWindows
{
    public sealed class Window
    {
        public bool Open;
        public Vector2 Position = new(100, 100);
        public Vector2 Size = new(400, 300);
        public bool Clamps = true;
        public List<string> Texts = [];
        /// <summary>Texts with geometry (height, clip); used instead of <see cref="Texts"/> when set.</summary>
        public Func<List<OwnedWindowText>>? Items;
        public Dictionary<string, Action> Steps = new();
        /// <summary>What the <c>Controls</c> probe answers; when unset, <see cref="Extra"/> and every <see cref="Lists"/> entry.</summary>
        public Func<IReadOnlyList<OwnedWindowControl>>? Controls;
        /// <summary>Controls besides the lists (a dropdown that may be picked, a search field).</summary>
        public List<Func<OwnedWindowControl>> Extra = [];
        public readonly Dictionary<string, FakeList> Lists = new();
        /// <summary>Runs when the probe opens the window (a reopened window starts without its search, like the real one).</summary>
        public Action? OnOpen;

        /// <summary>
        /// A recycled list: offered as a <see cref="OwnedWindowControlKind.List"/> control, with the steps
        /// <c>list:&lt;name&gt;:end|start</c> moving its first row like the real list (clamped).
        /// </summary>
        public FakeList List(string name, int total, int visible)
        {
            var list = new FakeList { Total = total, Visible = visible };
            Lists[name] = list;
            Steps[$"list:{name}:end"] = () => list.ScrollTo(int.MaxValue);
            Steps[$"list:{name}:start"] = () => list.ScrollTo(0);
            return list;
        }

        internal IReadOnlyList<OwnedWindowControl> AllControls() =>
            Controls?.Invoke() ?? [.. Extra.Select(e => e()), .. Lists.Select(kv => kv.Value.Control(kv.Key))];
    }

    public sealed class FakeList
    {
        public int Total;
        public int Visible;
        public int First;

        public void ScrollTo(int row) => First = Math.Clamp(row, 0, Math.Max(0, Total - Visible));

        public OwnedWindowControl Control(string name) =>
            new(name, OwnedWindowControlKind.List, [], null, First, Total, Math.Min(Visible, Total));

        /// <summary>The rows the list shows now, as the window draws them: one text per row, 28 px apart.</summary>
        public List<OwnedWindowText> Rows(IReadOnlyList<string> all) =>
            all.Skip(First).Take(Visible).Select((t, i) => new OwnedWindowText(t, 200, 60, false, 0, 40 + i * 28)).ToList();
    }

    public readonly Dictionary<string, Window> Windows = new();
    public readonly OwnedWindowsService Service = new();
    public readonly Vector2 Screen = new(1920, 1080);

    public FakeWindows()
    {
        foreach (var id in new[] { OwnedWindowIds.Config, OwnedWindowIds.FirstTime, OwnedWindowIds.VoiceClipManager,
                     OwnedWindowIds.VoiceClipDetail, OwnedWindowIds.GameDataTools, OwnedWindowIds.Changelog, OwnedWindowIds.TextView,
                     OwnedWindowIds.GameVoiceCharacters, OwnedWindowIds.GameVoiceCharacterDetail })
            Windows[id] = new Window();
        Service.ProbeRequested += Handle;
    }

    public Window this[string id] => Windows[id];

    /// <summary>
    /// Step <c>text:&lt;list&gt;:open-first</c> in <paramref name="windowId"/>: opens the text-view popup with what
    /// <paramref name="first"/> returns (the first visible row's title and full text), nothing when it returns null.
    /// </summary>
    public void TextOpenFirst(string windowId, string list, Func<(string Title, string Text)?> first) =>
        this[windowId].Steps[$"text:{list}:open-first"] = () =>
        {
            if (first() is { } shown) ShowFullText(shown.Title, shown.Text);
        };

    /// <summary>The popup as the real one draws it: its label, the title line and one body node per line (verbatim), Close.</summary>
    public void ShowFullText(string title, string text)
    {
        var popup = this[OwnedWindowIds.TextView];
        popup.Open = true;
        popup.Items = () =>
        [
            new OwnedWindowText("Full text", 200, 60, false, 0, 0),
            new OwnedWindowText(title, 500, 100, false, 10, 20, Verbatim: true),
            .. text.Split('\n').Select((line, i) => new OwnedWindowText(line, 500, 100, true, 10, 40 + i * 20, Verbatim: true)),
            new OwnedWindowText("Close", 80, 40, false, 10, 460),
        ];
    }

    private void Handle(OwnedWindowsProbe p)
    {
        p.Handled = true;
        if (p.Kind == OwnedWindowProbeKind.Snapshot)
        {
            p.Windows = Windows.Select(kv => new OwnedWindowState(kv.Key, kv.Value.Open, kv.Value.Open, kv.Value.Position,
                kv.Value.Size, Screen, kv.Value.Open ? kv.Value.Items?.Invoke() ?? kv.Value.Texts.Select((t, i) => new OwnedWindowText(t, 300, 50, false, 0, i)).ToList() : [])).ToList();
            return;
        }
        var w = Windows[p.WindowId!];
        switch (p.Kind)
        {
            case OwnedWindowProbeKind.Open:
                w.Open = true;
                w.OnOpen?.Invoke();
                break;
            case OwnedWindowProbeKind.Close: w.Open = false; break;
            case OwnedWindowProbeKind.Move:
                w.Position = w.Clamps
                    ? Vector2.Clamp(p.Position, -w.Size / 2, Screen - w.Size / 2)
                    : p.Position;
                break;
            case OwnedWindowProbeKind.SweepSteps: p.Steps = w.Steps.Keys.ToList(); break;
            case OwnedWindowProbeKind.Controls: p.Controls = w.AllControls(); break;
            case OwnedWindowProbeKind.RunStep:
                if (w.Steps.TryGetValue(p.Step!, out var run)) run();
                else p.Error = $"no step {p.Step}";
                break;
        }
    }
}
