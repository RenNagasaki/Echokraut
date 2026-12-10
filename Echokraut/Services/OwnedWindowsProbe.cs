using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Echokraut.Services;

/// <summary>Internal names of the own native windows (the <c>InternalName</c> each window is created with).</summary>
public static class OwnedWindowIds
{
    public const string Config = "EchokrautSettings";
    public const string FirstTime = "EchokrautFirstTime";
    public const string VoiceClipManager = "EchokrautEncounters";
    public const string VoiceClipDetail = "EchokrautEncounterDetail";
    public const string GameDataTools = "EchokrautGameTools";
    public const string Changelog = "EchokrautChangelog";
    /// <summary>"Edit Character" popup, opened from the VCM (<see cref="OwnedWindowActions.EditCharacter"/>).</summary>
    public const string NpcEdit = "EKNpcEdit";
    /// <summary>Read-only full-text popup, opened from a row of a recycled list (log entry, clip text).</summary>
    public const string TextView = "EKTextView";
    /// <summary>Game-voice characters list (top level: Voices tab, NPC edit, Game Data Tools).</summary>
    public const string GameVoiceCharacters = "EKGameVoiceCharacters";
    /// <summary>One game-voice character, opened only from the list window or the NPC edit window.</summary>
    public const string GameVoiceCharacterDetail = "EKGameVoiceCharacterDetail";
}

/// <summary>
/// Names of the config window's clicks WITH a side effect (plan › B8): runnable through
/// <see cref="OwnedWindowProbeKind.RunStep"/> but never listed by <see cref="OwnedWindowProbeKind.SweepSteps"/>.
/// </summary>
public static class OwnedWindowActions
{
    /// <summary>The wrapper button on the Backend tab: "Check for updates", then "Update".</summary>
    public const string WrapperUpdate = "action:wrapper-update";

    /// <summary>A pick of that engine's entry in the Backend tab's engine dropdown, through the dropdown's handler.</summary>
    public static string EnginePick(string engineId) => $"action:engine-pick:{engineId}";

    /// <summary>VCM: opens "Edit Character" for the NPC of that name (client language), as its detail window's button does.</summary>
    public const string EditCharacterPrefix = "action:edit-character";
    public static string EditCharacter(string npcName) => $"{EditCharacterPrefix}:{npcName}";

    /// <summary>"Edit Character": its Save and Cancel buttons.</summary>
    public const string NpcEditSave = "action:npc-edit-save";
    public const string NpcEditCancel = "action:npc-edit-cancel";

    /// <summary>Game Data Tools › Assign game voices: Load report, Assign, Export for the repo.</summary>
    public const string AssignLoad = "action:gva-load";
    public const string AssignAssign = "action:gva-assign";
    public const string AssignExport = "action:gva-export";

    /// <summary>Game-voice characters window: "Export for the repo" (writes the harvest file, may ask to drop own copies).</summary>
    public const string GameVoiceCharactersExport = "action:gvc-export";

    /// <summary>Game-voice characters window: opens the detail of the character with that id, as its row does.</summary>
    public const string GameVoiceCharacterOpenPrefix = "action:gvc-open";
    public static string GameVoiceCharacterOpen(string characterId) => $"{GameVoiceCharacterOpenPrefix}:{characterId}";

    /// <summary>Game-voice characters window: "Take over" of the automatic speaker with that owner (normalized English name).</summary>
    public const string GameVoiceCharacterTakeOverPrefix = "action:gvc-take-over";
    public static string GameVoiceCharacterTakeOver(string owner) => $"{GameVoiceCharacterTakeOverPrefix}:{owner}";

    /// <summary>Game-voice character detail: the Tokens tab's "Show all tokens" checkbox (argument on/off).</summary>
    public const string GameVoiceTokenShowAllPrefix = "action:gvc-token-show-all";
    public static string GameVoiceTokenShowAll(bool on) => $"{GameVoiceTokenShowAllPrefix}:{(on ? "on" : "off")}";

    /// <summary>"Edit Character": the game-voice button (opens, creates or shows the conflicting game-voice character).</summary>
    public const string NpcEditGameVoice = "action:npc-edit-game-voice";
}

/// <summary>What a probe asks the window manager to do (plan <c>docs/plans/ingame-e2e.md</c> › B5).</summary>
public enum OwnedWindowProbeKind
{
    /// <summary>State of every own window, with the visible texts of the open ones.</summary>
    Snapshot,
    Open,
    Close,
    /// <summary>Moves the window's top-left corner to <see cref="OwnedWindowsProbe.Position"/> (screen pixels).</summary>
    Move,
    /// <summary>The side-effect-free steps the window offers (tabs, dropdown open/close, list end/start, safe buttons).</summary>
    SweepSteps,
    /// <summary>Runs <see cref="OwnedWindowsProbe.Step"/> once, like a click on that node.</summary>
    RunStep,
    /// <summary>
    /// The window's dropdowns that may be picked, its sliders, inputs, buttons and lists with their current values (plan › C1).
    /// A pick runs as step <c>pick:&lt;name&gt;:&lt;index&gt;</c>, a slide as <c>slide:&lt;name&gt;=&lt;value&gt;</c>, typing into a
    /// search field as <c>type:&lt;name&gt;=&lt;text&gt;</c>.
    /// </summary>
    Controls,
}

/// <summary>Kind of an <see cref="OwnedWindowControl"/>.</summary>
public enum OwnedWindowControlKind { Pick, Slider, Input, Button, List }

/// <summary>
/// One control of a window as the E2E stage <c>ui</c> may drive it (plan › C1): a dropdown (options + selected), a
/// slider (range + value read from the game's component), a search field, a button state or a recycled list.
/// <see cref="OwnedWindowControlKind.List"/>: <c>Min</c> = first visible row index,
/// <c>Max</c> = total rows, <c>Value</c> = visible row count, <c>Selected</c> = null, no options.
/// </summary>
public sealed record OwnedWindowControl(string Name, OwnedWindowControlKind Kind, IReadOnlyList<string> Options, string? Selected,
    int Min, int Max, int Value);

/// <summary>
/// One visible text node of a window: its text, the size the node has, the size the text needs and where it
/// sits on the screen (to read lists top to bottom). Sizes are in screen pixels like the position (scaled by the
/// window's scale). <see cref="InClip"/> is false when the text reaches out of the area a clipping ancestor (a scroll
/// panel) shows, so part of it is not drawn. <see cref="Verbatim"/> marks data the window shows as it is (a log row),
/// not a label of its own: such a text is never a missing translation.
/// </summary>
public sealed record OwnedWindowText(string Text, float NodeWidth, float DrawWidth, bool Wraps, float ScreenX = 0, float ScreenY = 0,
    float NodeHeight = 0, float DrawHeight = 0, bool InClip = true, bool Verbatim = false)
{
    /// <summary>A single-line text that needs more room than its node gives it (1 px slack for rounding).</summary>
    public bool Overflows => !Wraps && NodeWidth > 0 && DrawWidth > NodeWidth + ProbeGeometry.Slack;

    /// <summary>A wrapping text whose lines need more height than its node gives it (1 px slack).</summary>
    public bool CutVertically => Wraps && NodeHeight > 0 && DrawHeight > NodeHeight + ProbeGeometry.Slack;

    /// <summary>The area the text takes on the screen: the larger of node and drawn size per axis.</summary>
    public ProbeRect Rect => new(ScreenX, ScreenY, Math.Max(NodeWidth, DrawWidth), Math.Max(NodeHeight, DrawHeight));
}

/// <summary>An axis-aligned screen rectangle in pixels.</summary>
public readonly record struct ProbeRect(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
}

/// <summary>
/// The pure geometry behind <see cref="OwnedWindowText"/> (the ATK walk only reads node fields and calls these):
/// scaling node sizes into screen pixels, intersecting clip areas down the node tree, and the inside test.
/// </summary>
public static class ProbeGeometry
{
    /// <summary>Rounding slack in pixels for every size comparison.</summary>
    public const float Slack = 1f;

    /// <summary>A node rect on the screen: the position is already in screen pixels, the size is scaled.</summary>
    public static ProbeRect NodeRect(float screenX, float screenY, float width, float height, float scale) =>
        new(screenX, screenY, width * scale, height * scale);

    /// <summary>
    /// A text node as the probe reports it: node and drawn sizes scaled like <see cref="NodeRect"/>, <c>InClip</c> judged
    /// against <paramref name="clip"/>.
    /// </summary>
    public static OwnedWindowText Text(string text, float screenX, float screenY, float nodeWidth, float nodeHeight,
        float drawWidth, float drawHeight, bool wraps, float scale, ProbeRect? clip)
    {
        var node = NodeRect(screenX, screenY, nodeWidth, nodeHeight, scale);
        var drawn = NodeRect(screenX, screenY, drawWidth, drawHeight, scale);
        var item = new OwnedWindowText(text, node.Width, drawn.Width, wraps, screenX, screenY, node.Height, drawn.Height);
        return item with { InClip = Inside(item.Rect, clip) };
    }

    /// <summary>The area both clips show; null for "no clip yet". Disjoint clips give an empty rect.</summary>
    public static ProbeRect? Intersect(ProbeRect? clip, ProbeRect next)
    {
        if (clip is not { } c) return next;
        var x = Math.Max(c.X, next.X);
        var y = Math.Max(c.Y, next.Y);
        var right = Math.Min(c.Right, next.Right);
        var bottom = Math.Min(c.Bottom, next.Bottom);
        return new ProbeRect(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y));
    }

    /// <summary>True when <paramref name="inner"/> lies inside <paramref name="clip"/> (1 px slack); no clip = inside.</summary>
    public static bool Inside(ProbeRect inner, ProbeRect? clip) =>
        clip is not { } c
        || (inner.X >= c.X - Slack && inner.Y >= c.Y - Slack && inner.Right <= c.Right + Slack && inner.Bottom <= c.Bottom + Slack);

    /// <summary>True when the two rects share more than the slack on both axes.</summary>
    public static bool Overlap(ProbeRect a, ProbeRect b) =>
        Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X) > Slack && Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y) > Slack;
}

/// <summary>
/// One own window as the game draws it. Position and size in screen pixels (size scaled). <see cref="Title"/> is set once
/// when the window is built (plugin load), so it keeps the client language under <c>Loc.Override</c>.
/// </summary>
public sealed record OwnedWindowState(string Id, bool IsOpen, bool Alive, Vector2 Position, Vector2 Size,
    Vector2 Screen, IReadOnlyList<OwnedWindowText> Texts, string Title = "")
{
    /// <summary>Share of the window's width (X) and height (Y) that lies on the screen, 0..1 each.</summary>
    public Vector2 VisibleFraction => VisibleShare(Position, Size, Screen);

    internal static Vector2 VisibleShare(Vector2 position, Vector2 size, Vector2 screen)
    {
        static float Axis(float start, float length, float screenLength)
        {
            if (length <= 0) return 0;
            var visible = Math.Min(start + length, screenLength) - Math.Max(start, 0);
            return Math.Clamp(visible / length, 0, 1);
        }
        return new Vector2(Axis(position.X, size.X, screen.X), Axis(position.Y, size.Y, screen.Y));
    }

    /// <summary>True when one visible text node shows exactly <paramref name="text"/>.</summary>
    public bool Shows(string text) => Texts.Any(t => string.Equals(t.Text, text, StringComparison.Ordinal));
}

/// <summary>
/// A request to the window manager, handled synchronously on the framework thread by
/// <see cref="IOwnedWindowsService.Probe"/>: the caller reads the result fields right after the call.
/// </summary>
public sealed class OwnedWindowsProbe
{
    public OwnedWindowsProbe(OwnedWindowProbeKind kind, string? windowId = null, Vector2 position = default, string? step = null)
    {
        Kind = kind;
        WindowId = windowId;
        Position = position;
        Step = step;
    }

    public OwnedWindowProbeKind Kind { get; }
    public string? WindowId { get; }
    public Vector2 Position { get; }
    public string? Step { get; }

    /// <summary>Set by the handler. False = nobody handled the probe (no window manager).</summary>
    public bool Handled { get; set; }

    /// <summary>Why the probe could not be done (unknown window, unknown step, window closed …), null when it was.</summary>
    public string? Error { get; set; }

    public IReadOnlyList<OwnedWindowState> Windows { get; set; } = [];
    public IReadOnlyList<string> Steps { get; set; } = [];
    public IReadOnlyList<OwnedWindowControl> Controls { get; set; } = [];
}
