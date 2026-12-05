using System;
using System.Collections.Generic;
using System.Linq;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// The judgements of the E2E stage <c>ui</c> (plan docs/plans/ingame-e2e.md › B5) over what the windows
/// show, kept apart from the game so they are unit-tested: static labels for a close/reopen compare,
/// untranslated texts, the rendered engine dropdown against its expected entries, the screen clamp.
/// </summary>
public static class E2eUiChecks
{
    /// <summary>The texts that are a fixed UI label (one of <paramref name="labels"/>), each once.</summary>
    public static SortedSet<string> StaticLabels(IEnumerable<OwnedWindowText> texts, ISet<string> labels)
        => new(texts.Select(t => t.Text).Where(labels.Contains), StringComparer.Ordinal);

    /// <summary>"lost a, b; gained c" between two label sets, null when they are equal.</summary>
    public static string? LabelDiff(ISet<string> before, ISet<string> after)
    {
        var lost = before.Where(l => !after.Contains(l)).ToList();
        var gained = after.Where(l => !before.Contains(l)).ToList();
        if (lost.Count == 0 && gained.Count == 0) return null;
        var parts = new List<string>();
        if (lost.Count > 0) parts.Add("lost " + string.Join(", ", lost.Select(Quote)));
        if (gained.Count > 0) parts.Add("gained " + string.Join(", ", gained.Select(Quote)));
        return string.Join("; ", parts);
    }

    /// <summary>
    /// Texts a non-English client shows in English: a text that is a translation key (the English
    /// original) while that language has a different translation (the call site skipped <c>Loc.S</c>),
    /// or has none at all (the key is missing). A key whose translation is the same word is fine.
    /// </summary>
    public static IReadOnlyList<string> Untranslated(IEnumerable<string> texts, ISet<string> keys,
        Func<string, string?> translation)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var text in texts)
        {
            if (!keys.Contains(text)) continue;
            var translated = translation(text);
            if (translated == null) found.Add($"{Quote(text)} (no translation)");
            else if (!string.Equals(translated, text, StringComparison.Ordinal)) found.Add($"{Quote(text)} (translation {Quote(translated)} not used)");
        }
        return found.ToList();
    }

    /// <summary>
    /// The open engine dropdown against the entries it should list (<paramref name="expected"/>, in order):
    /// the closed dropdown shows <paramref name="selected"/>; opening adds one option node per entry, read
    /// top to bottom, which must be the first entries in order (a list shorter than the catalog scrolls),
    /// none cut off. Null when it matches, else what is wrong.
    /// </summary>
    public static string? DropdownProblem(IReadOnlyList<OwnedWindowText> closed, IReadOnlyList<OwnedWindowText> open,
        IReadOnlyList<string> expected, string selected)
    {
        var problems = new List<string>();
        if (expected.Count == 0) return "no expected entries";
        if (!closed.Any(t => t.Text == selected)) problems.Add($"closed dropdown does not show the selected {Quote(selected)}");

        var rendered = RenderedOptions(closed, open, expected);

        if (rendered.Count == 0) problems.Add("no option appeared when opened");
        else
        {
            var names = rendered.Select(t => t.Text).ToList();
            var want = expected.Take(names.Count).ToList();
            if (!names.SequenceEqual(want, StringComparer.Ordinal))
                problems.Add($"options {string.Join(" | ", names.Select(Quote))} != expected {string.Join(" | ", want.Select(Quote))}");
            foreach (var cut in rendered.Where(t => t.Overflows))
                problems.Add($"{Quote(cut.Text)} cut off ({cut.DrawWidth:0} px text in {cut.NodeWidth:0} px)");
        }
        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    /// <summary>The option nodes an opened dropdown added for <paramref name="expected"/> labels, top to bottom.</summary>
    private static List<OwnedWindowText> RenderedOptions(IReadOnlyList<OwnedWindowText> closed, IReadOnlyList<OwnedWindowText> open,
        IReadOnlyList<string> expected)
    {
        var labels = expected.ToHashSet(StringComparer.Ordinal);
        // One closed occurrence per label is the dropdown's own label (or another node showing the same text).
        var closedCount = closed.Where(t => labels.Contains(t.Text)).GroupBy(t => t.Text).ToDictionary(g => g.Key, g => g.Count());
        var rendered = new List<OwnedWindowText>();
        foreach (var group in open.Where(t => labels.Contains(t.Text)).GroupBy(t => t.Text))
        {
            var extra = group.OrderBy(t => t.ScreenY).ToList();
            var skip = closedCount.GetValueOrDefault(group.Key);
            // The label occurrence stays where it was; the option sits elsewhere. Drop the ones nearest the label.
            rendered.AddRange(skip >= extra.Count ? [] : extra.Skip(skip));
        }
        return rendered.OrderBy(t => t.ScreenY).ToList();
    }

    /// <summary>
    /// A short dropdown that must show every entry at once (the OmniVoice diffusion steps): <see cref="DropdownProblem"/>,
    /// plus exactly as many options as expected, each fully inside the area its panel shows.
    /// </summary>
    public static string? FullDropdownProblem(IReadOnlyList<OwnedWindowText> closed, IReadOnlyList<OwnedWindowText> open,
        IReadOnlyList<string> expected, string selected)
    {
        var problems = new List<string>();
        if (DropdownProblem(closed, open, expected, selected) is { } basic) problems.Add(basic);
        var rendered = RenderedOptions(closed, open, expected);
        if (rendered.Count > 0 && rendered.Count != expected.Count)
        {
            var shown = rendered.Select(r => r.Text).ToHashSet(StringComparer.Ordinal);
            var missing = expected.Where(e => !shown.Contains(e)).ToList();
            problems.Add($"{rendered.Count} of {expected.Count} options shown"
                + (missing.Count > 0 ? $", missing {string.Join(", ", missing.Select(m => Quote(m) + CutNote(m, closed, open)))}" : ""));
        }
        foreach (var hidden in rendered.Where(r => !r.InClip)) problems.Add($"option {Quote(hidden.Text)} outside the visible area");
        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    /// <summary>
    /// " (cut to '...')" when the opened list shows <paramref name="label"/> shortened with an ellipsis (a node with
    /// the ellipsis flag holds the shortened text), empty otherwise.
    /// </summary>
    private static string CutNote(string label, IReadOnlyList<OwnedWindowText> closed, IReadOnlyList<OwnedWindowText> open)
    {
        var before = closed.Select(t => t.Text).ToHashSet(StringComparer.Ordinal);
        var cut = open.FirstOrDefault(t => !before.Contains(t.Text) && Stem(t.Text) is { Length: > 0 } stem
                                           && stem.Length < label.Length && label.StartsWith(stem, StringComparison.Ordinal));
        return cut == null ? "" : $" (cut to {Quote(cut.Text)})";

        static string? Stem(string text) =>
            text.EndsWith("...", StringComparison.Ordinal) ? text[..^3]
            : text.EndsWith('…') ? text[..^1]
            : null;
    }

    /// <summary>
    /// Texts of <paramref name="group"/> (indexes into <paramref name="all"/>) that overlap another text of
    /// <paramref name="all"/>. Compared by index, never by value: two equal records at one place (a stale node under a
    /// fresh one) are exactly the overlap to catch. Each pair is named once. Null when nothing overlaps.
    /// </summary>
    public static string? OverlapProblem(IReadOnlyCollection<int> group, IReadOnlyList<OwnedWindowText> all)
    {
        var problems = new List<string>();
        foreach (var own in group.Order())
        {
            var a = all[own];
            for (var i = 0; i < all.Count; i++)
            {
                if (i == own || (group.Contains(i) && i < own)) continue;
                var b = all[i];
                if (ProbeGeometry.Overlap(a.Rect, b.Rect))
                    problems.Add($"{Quote(a.Text)} {Describe(a.Rect)} overlaps {Quote(b.Text)} {Describe(b.Rect)}");
            }
        }
        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    /// <summary>
    /// An option group as the user must see it: every <paramref name="required"/> text shown, no <paramref name="absent"/>
    /// text shown, none of the group cut off or outside its panel's visible area, none overlapping another text, and every
    /// text below the group up to the next section header (<paramref name="isSectionHeader"/>) inside the visible area.
    /// </summary>
    public static string? OptionGroupProblem(IReadOnlyList<OwnedWindowText> texts, IReadOnlyList<string> required,
        IEnumerable<string> absent, Func<string, bool> isSectionHeader)
    {
        var problems = new List<string>();
        var group = new List<int>();
        foreach (var text in required)
        {
            var index = -1;
            for (var i = 0; i < texts.Count && index < 0; i++)
                if (string.Equals(texts[i].Text, text, StringComparison.Ordinal)) index = i;
            if (index < 0) problems.Add($"{Quote(text)} not shown");
            else if (!group.Contains(index)) group.Add(index);
        }
        foreach (var text in absent.Where(a => a.Length > 0 && texts.Any(t => string.Equals(t.Text, a, StringComparison.Ordinal))))
            problems.Add($"{Quote(text)} shown");
        if (group.Count > 0)
        {
            if (CutProblem(group.Select(i => texts[i])) is { } cut) problems.Add(cut);
            if (OverlapProblem(group, texts) is { } overlap) problems.Add(overlap);
            var top = group.Min(i => texts[i].ScreenY);
            var end = texts.Where(t => t.ScreenY > top && isSectionHeader(t.Text)).Select(t => t.ScreenY).DefaultIfEmpty(float.MaxValue).Min();
            for (var i = 0; i < texts.Count; i++)
            {
                var t = texts[i];
                if (group.Contains(i) || t.ScreenY <= top || t.ScreenY >= end || t.InClip) continue;
                problems.Add($"{Quote(t.Text)} {Describe(t.Rect)} below the options outside the visible area");
            }
        }
        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    /// <summary>
    /// Mixed state 2 (installer too old to pass the OmniVoice steps): the change of <paramref name="target"/> steps must not
    /// restart the engine. Proof: an Info entry of the change naming "not restarting" among <paramref name="added"/> log
    /// entries, the engine never starting, never down, and no new installer Mode line. One problem per missing proof.
    /// </summary>
    public static IReadOnlyList<string> NoRestartProblems(IReadOnlyList<Echotools.Logging.DataClasses.LogMessage> added, int target,
        bool sawStarting, bool sawStopped, int newModeLines)
    {
        var problems = new List<string>();
        var change = $"OmniVoice steps set to {target.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        var info = added.Any(m => m.Type == Echotools.Logging.Enums.LogType.Info
            && m.Message.Contains(change, StringComparison.Ordinal) && m.Message.Contains("not restarting", StringComparison.Ordinal));
        if (!info)
        {
            var restart = added.FirstOrDefault(m => m.Message.Contains(change, StringComparison.Ordinal));
            problems.Add(restart == null
                ? $"no log entry '{change}; not restarting'"
                : $"log says {Quote(restart.Message)} instead of 'not restarting'");
        }
        if (sawStarting) problems.Add("engine was starting (restarted)");
        if (sawStopped) problems.Add("engine was not running for a moment");
        if (newModeLines > 0) problems.Add($"{newModeLines} new installer Mode line(s) (restarted)");
        return problems;
    }

    /// <summary>Texts not fully inside their panel's visible area or cut off (wide single line, too tall wrapped text).</summary>
    public static string? CutProblem(IEnumerable<OwnedWindowText> texts)
    {
        var problems = new List<string>();
        foreach (var t in texts)
        {
            if (!t.InClip) problems.Add($"{Quote(t.Text)} {Describe(t.Rect)} outside the visible area");
            if (t.Overflows) problems.Add($"{Quote(t.Text)} cut off ({t.DrawWidth:0} px text in {t.NodeWidth:0} px)");
            if (t.CutVertically) problems.Add($"{Quote(t.Text)} cut off ({t.DrawHeight:0} px high text in {t.NodeHeight:0} px)");
        }
        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    private static string Describe(ProbeRect r) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"at ({r.X:0},{r.Y:0}) {r.Width:0}x{r.Height:0}");

    /// <summary>Null when at least <paramref name="minShare"/> of the window's width and height is on the screen.</summary>
    public static string? ClampProblem(OwnedWindowState state, float minShare = 0.5f)
    {
        var share = state.VisibleFraction;
        const float slack = 0.001f;
        return share.X + slack >= minShare && share.Y + slack >= minShare
            ? null
            : $"{state.Id} at ({state.Position.X:0}, {state.Position.Y:0}) size {state.Size.X:0}x{state.Size.Y:0} on {state.Screen.X:0}x{state.Screen.Y:0}: {share.X:P0} x {share.Y:P0} visible";
    }

    /// <summary>
    /// Texts still in the client language while the window texts are switched to another one (stage <c>ui</c>, part
    /// <c>lang</c>): a text that is the client translation of a key but neither that key nor its translation in the
    /// shown language — a node that kept the text it was built with. Words both languages share are not flagged.
    /// </summary>
    public static IReadOnlyList<string> StaleLanguage(IEnumerable<string> texts, IEnumerable<string> keys,
        Func<string, string?> clientTranslation, Func<string, string?> shownTranslation)
    {
        var byClientText = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (clientTranslation(key) is not { } client || client == key) continue;
            if (!byClientText.TryGetValue(client, out var list)) byClientText[client] = list = [];
            list.Add(key);
        }
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var text in texts)
        {
            if (!byClientText.TryGetValue(text, out var owners)) continue;
            if (owners.Any(k => k == text || (shownTranslation(k) ?? k) == text)) continue;
            found.Add($"{Quote(text)} (shown language: {Quote(shownTranslation(owners[0]) ?? owners[0])})");
        }
        return found.ToList();
    }

    /// <summary>After picking <paramref name="picked"/>: the dropdown must hold it and show it (part <c>controls</c>, plan › C1).</summary>
    public static string? PickProblem(string? selectedAfter, string picked, bool shown)
    {
        if (selectedAfter != picked) return $"holds {Quote(selectedAfter ?? "nothing")} after picking {Quote(picked)}";
        return shown ? null : $"{Quote(picked)} not shown after the pick";
    }

    /// <summary>Values a slider is moved to: both ends, the middle, then its original.</summary>
    public static IReadOnlyList<int> SliderTargets(int min, int max, int original) => [min, max, min + (max - min) / 2, original];

    /// <summary>The slider must show <paramref name="expected"/> and its option hold it (value / 100).</summary>
    public static string? SliderProblem(int expected, int shown, float option)
    {
        var problems = new List<string>();
        if (shown != expected) problems.Add($"shows {shown} instead of {expected}");
        var stored = (int)MathF.Round(option * 100);
        if (stored != expected) problems.Add($"option holds {stored} instead of {expected}");
        return problems.Count == 0 ? null : string.Join(", ", problems);
    }

    /// <summary>
    /// A recycled list walked to its end and back: at least <paramref name="atLeast"/> rows, the end shows the last
    /// <paramref name="visible"/> rows (the last name, not the first one unless everything fits), the start row 0 again.
    /// </summary>
    public static string? ListScrollProblem(int total, int atLeast, int firstAtEnd, int visible, int firstAfterBack,
        bool lastNameShown, bool firstNameShownAtEnd)
    {
        var problems = new List<string>();
        if (total < atLeast) problems.Add($"counts {total} rows, expected at least {atLeast}");
        var end = Math.Max(0, total - visible);
        if (firstAtEnd != end) problems.Add($"at the end the first visible row is {firstAtEnd}, expected {end} ({total} rows, {visible} visible)");
        if (firstAfterBack != 0) problems.Add($"back at the start the first visible row is {firstAfterBack}");
        if (!lastNameShown) problems.Add("the last row's name is not shown at the end");
        if (firstNameShownAtEnd && total > visible) problems.Add("the first row's name is still shown at the end");
        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    /// <summary>A walk judged on the row mechanics only (no expected names: a list whose content keeps changing).</summary>
    public static string? ListScrollProblem(int total, int atLeast, int firstAtEnd, int visible, int firstAfterBack) =>
        ListScrollProblem(total, atLeast, firstAtEnd, visible, firstAfterBack, lastNameShown: true, firstNameShownAtEnd: false);

    /// <summary>
    /// The lines of the text-view popup's body, top to bottom: its verbatim texts without the first one (the title line).
    /// One body node per line of the text (<c>TextViewChunks</c>); a line longer than a chunk spans several nodes.
    /// </summary>
    public static IReadOnlyList<string> FullTextLines(OwnedWindowState popup) =>
        popup.Texts.Where(t => t.Verbatim).OrderBy(t => t.ScreenY).ThenBy(t => t.ScreenX).Skip(1).Select(t => t.Text).ToList();

    /// <summary>The popup must be open and its body show exactly <paramref name="expected"/> (a clip's stored text).</summary>
    public static string? FullTextProblem(OwnedWindowState? popup, string expected)
    {
        if (popup is not { IsOpen: true }) return "the full-text window did not open";
        var shown = string.Join("\n", FullTextLines(popup));
        var want = expected.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return string.Equals(shown, want, StringComparison.Ordinal) ? null : $"the full-text window shows {Quote(shown)} instead of {Quote(want)}";
    }

    private static readonly System.Text.RegularExpressions.Regex LogHeadLine =
        new(@"^\d{2}:\d{2}:\d{2}  \S.*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// The popup must be open on a log entry: first body line <c>HH:mm:ss  Title</c> (optionally <c>  [id]</c>; an empty
    /// method shows as <c>-</c>), second line the message, not empty.
    /// </summary>
    public static string? LogEntryTextProblem(OwnedWindowState? popup)
    {
        if (popup is not { IsOpen: true }) return "the full-text window did not open";
        var lines = FullTextLines(popup);
        if (lines.Count == 0) return "the full-text window shows no text";
        var problems = new List<string>();
        if (!LogHeadLine.IsMatch(lines[0])) problems.Add($"first line {Quote(lines[0])} is not 'HH:mm:ss  Title'");
        if (lines.Count < 2 || lines[1].Trim().Length == 0) problems.Add("no message line below the first one");
        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    /// <summary>
    /// True when a text shows <paramref name="name"/> as a list row label: the name itself or the name with a
    /// parenthesized suffix (the narrator row reads <c>Name (Narrator)</c>).
    /// </summary>
    public static bool ShowsName(IEnumerable<OwnedWindowText> texts, string name) =>
        texts.Any(t => string.Equals(t.Text, name, StringComparison.Ordinal) || t.Text.StartsWith(name + " (", StringComparison.Ordinal));

    /// <summary>A quest-type filter over seeded rows: at least the seeded rows of that type, fewer than without the filter.</summary>
    public static string? FilterProblem(int? filtered, int seededOfType, int? all)
    {
        if (filtered == null) return "no count shown";
        if (filtered < seededOfType) return $"shows {filtered} NPCs, the seed alone has {seededOfType} of that type";
        return all != null && filtered >= all ? $"not filtered ({filtered} of {all})" : null;
    }

    /// <summary>Voice names the Voices-tab search must keep for <paramref name="term"/>: name or note contains it, any case.</summary>
    public static HashSet<string> VoiceMatches(IEnumerable<(string Name, string Note)> voices, string term) =>
        voices.Where(v => v.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || v.Note.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(v => v.Name).ToHashSet(StringComparer.Ordinal);

    private static string Quote(string s) => "'" + s + "'";
}
