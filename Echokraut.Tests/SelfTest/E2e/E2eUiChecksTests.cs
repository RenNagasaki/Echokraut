using System.Collections.Generic;
using System.Numerics;
using Echokraut.Services;
using Echokraut.Services.SelfTest.E2e;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

public class E2eUiChecksTests
{
    private static OwnedWindowText T(string text, float y = 0, float nodeWidth = 200, float drawWidth = 50, bool wraps = false) =>
        new(text, nodeWidth, drawWidth, wraps, 0, y);

    [Fact]
    public void StaticLabels_KeepsOnlyKnownLabelsOnce()
    {
        var labels = new HashSet<string> { "Install", "Start" };

        var found = E2eUiChecks.StaticLabels([T("Install"), T("Running: 12 s"), T("Install"), T("Start")], labels);

        Assert.Equal(["Install", "Start"], found);
    }

    [Fact]
    public void LabelDiff_NamesWhatWasLostAndGained()
    {
        var diff = E2eUiChecks.LabelDiff(new SortedSet<string> { "Install", "Start" }, new SortedSet<string> { "Install", "Test" });

        Assert.Equal("lost 'Start'; gained 'Test'", diff);
        Assert.Null(E2eUiChecks.LabelDiff(new SortedSet<string> { "a" }, new SortedSet<string> { "a" }));
    }

    [Fact]
    public void Untranslated_FlagsSkippedAndMissingTranslations_NotSameWordOrData()
    {
        var keys = new HashSet<string> { "General", "Name", "Logs", "Install" };
        var de = new Dictionary<string, string> { ["General"] = "Allgemein", ["Name"] = "Name", ["Install"] = "Installieren" };

        var found = E2eUiChecks.Untranslated(["General", "Name", "Logs", "Installieren", "Tataru Taru"], keys,
            k => de.GetValueOrDefault(k));

        Assert.Equal(["'General' (translation 'Allgemein' not used)", "'Logs' (no translation)"], found);
    }

    private static readonly HashSet<string> LangKeys = ["General", "Name", "Install", "Logs"];
    private static readonly Dictionary<string, string> De = new() { ["General"] = "Allgemein", ["Name"] = "Name", ["Install"] = "Installieren" };
    private static readonly Dictionary<string, string> Ja = new() { ["General"] = "一般", ["Name"] = "名前", ["Install"] = "インストール" };

    [Fact]
    public void StaleLanguage_JapaneseShown_FlagsTextsLeftInTheGermanClient()
    {
        var found = E2eUiChecks.StaleLanguage(["Allgemein", "名前", "インストール", "Logs"], LangKeys,
            k => De.GetValueOrDefault(k), k => Ja.GetValueOrDefault(k));

        Assert.Equal(["'Allgemein' (shown language: '一般')"], found);
    }

    [Fact]
    public void StaleLanguage_EnglishShown_SharedWordAndKeyAreNotStale()
    {
        var found = E2eUiChecks.StaleLanguage(["Name", "General", "Installieren"], LangKeys,
            k => De.GetValueOrDefault(k), k => k);

        Assert.Equal(["'Installieren' (shown language: 'Install')"], found);
    }

    [Fact]
    public void StaleLanguage_EnglishClient_FindsNothing()
    {
        var found = E2eUiChecks.StaleLanguage(["Allgemein", "General"], LangKeys, _ => null, k => Ja.GetValueOrDefault(k));

        Assert.Empty(found);
    }

    [Fact]
    public void StaleLanguage_MissingShownTranslation_FallsBackToTheKey()
    {
        // "Logs" has no Japanese entry: the window shows the key, which is no client text either.
        var keys = new HashSet<string> { "Logs" };
        var de = new Dictionary<string, string> { ["Logs"] = "Protokolle" };

        Assert.Empty(E2eUiChecks.StaleLanguage(["Logs"], keys, k => de.GetValueOrDefault(k), _ => null));
        Assert.Equal(["'Protokolle' (shown language: 'Logs')"],
            E2eUiChecks.StaleLanguage(["Protokolle"], keys, k => de.GetValueOrDefault(k), _ => null));
    }

    [Fact]
    public void PickProblem_HeldAndShown_IsNull_ElseNamesWhatIsWrong()
    {
        Assert.Null(E2eUiChecks.PickProblem("Side Quest", "Side Quest", shown: true));
        Assert.Equal("holds 'All' after picking 'Side Quest'", E2eUiChecks.PickProblem("All", "Side Quest", shown: true));
        Assert.Equal("'Side Quest' not shown after the pick", E2eUiChecks.PickProblem("Side Quest", "Side Quest", shown: false));
    }

    [Fact]
    public void SliderProblem_ComparesShownValueAndStoredOption()
    {
        Assert.Null(E2eUiChecks.SliderProblem(30, 30, 0.3f));
        Assert.Equal("shows 0 instead of 200, option holds 100 instead of 200", E2eUiChecks.SliderProblem(200, 0, 1f));
    }

    [Theory]
    [InlineData(45, 40, 130, null)]
    [InlineData(40, 40, 130, null)]
    [InlineData(39, 40, 130, "shows 39 NPCs, the seed alone has 40 of that type")]
    [InlineData(130, 40, 130, "not filtered (130 of 130)")]
    [InlineData(null, 40, 130, "no count shown")]
    public void FilterProblem_BetweenSeedAndAll(int? filtered, int seeded, int? all, string? expected) =>
        Assert.Equal(expected, E2eUiChecks.FilterProblem(filtered, seeded, all));

    [Fact]
    public void VoiceMatches_NameOrNote_AnyCase()
    {
        (string, string)[] voices = [("Male_Hyur_Calm", ""), ("Female_Elezen", "calm and soft"), ("Male_Roe", "loud")];

        Assert.Equal(["Female_Elezen", "Male_Hyur_Calm"], E2eUiChecks.VoiceMatches(voices, "CALM").Order());
        Assert.Empty(E2eUiChecks.VoiceMatches(voices, "zzEkE2Enomatch"));
    }

    private static readonly string[] Engines = ["XTTS (Quality 4/5)", "F5 (Quality 3/5)", "MOSS (light)"];

    [Fact]
    public void DropdownProblem_OptionsInCatalogOrder_IsNull()
    {
        IReadOnlyList<OwnedWindowText> closed = [T("XTTS (Quality 4/5)", y: 100)];
        IReadOnlyList<OwnedWindowText> open = [T("XTTS (Quality 4/5)", y: 100), T("MOSS (light)", y: 172),
            T("XTTS (Quality 4/5)", y: 124), T("F5 (Quality 3/5)", y: 148)];

        Assert.Null(E2eUiChecks.DropdownProblem(closed, open, Engines, "XTTS (Quality 4/5)"));
    }

    [Fact]
    public void DropdownProblem_WrongOrder_CutOffText_AndMissingSelection_AreAllNamed()
    {
        IReadOnlyList<OwnedWindowText> closed = [T("something else", y: 100)];
        IReadOnlyList<OwnedWindowText> open = [T("F5 (Quality 3/5)", y: 124), T("XTTS (Quality 4/5)", y: 148, nodeWidth: 80, drawWidth: 140)];

        var problem = E2eUiChecks.DropdownProblem(closed, open, Engines, "XTTS (Quality 4/5)");

        Assert.NotNull(problem);
        Assert.Contains("does not show the selected 'XTTS (Quality 4/5)'", problem);
        Assert.Contains("options 'F5 (Quality 3/5)' | 'XTTS (Quality 4/5)' != expected 'XTTS (Quality 4/5)' | 'F5 (Quality 3/5)'", problem);
        Assert.Contains("'XTTS (Quality 4/5)' cut off (140 px text in 80 px)", problem);
    }

    [Fact]
    public void DropdownProblem_NothingOpened_IsNamed()
    {
        IReadOnlyList<OwnedWindowText> closed = [T("XTTS (Quality 4/5)")];

        Assert.Equal("no option appeared when opened", E2eUiChecks.DropdownProblem(closed, closed, Engines, "XTTS (Quality 4/5)"));
    }

    [Fact]
    public void DropdownProblem_ShorterScrollingList_ComparesTheFirstEntries()
    {
        IReadOnlyList<OwnedWindowText> closed = [T("F5 (Quality 3/5)", y: 100)];
        IReadOnlyList<OwnedWindowText> open = [T("F5 (Quality 3/5)", y: 100), T("XTTS (Quality 4/5)", y: 124), T("F5 (Quality 3/5)", y: 148)];

        Assert.Null(E2eUiChecks.DropdownProblem(closed, open, Engines, "F5 (Quality 3/5)"));
    }

    [Fact]
    public void WrappedText_NeverOverflows()
    {
        Assert.False(T("long", nodeWidth: 10, drawWidth: 500, wraps: true).Overflows);
        Assert.True(T("long", nodeWidth: 10, drawWidth: 12).Overflows);
        Assert.False(T("fits", nodeWidth: 10, drawWidth: 11).Overflows); // 1 px slack
    }

    private static OwnedWindowState W(float x, float y) =>
        new("w", true, true, new Vector2(x, y), new Vector2(400, 200), new Vector2(1920, 1080), []);

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1720, 980, true)]     // exactly half of each axis on screen
    [InlineData(1721, 0, false)]      // one pixel less than half the width
    [InlineData(-200, -100, true)]
    [InlineData(-320, 0, false)]
    [InlineData(0, 2000, false)]      // entirely below the screen
    public void ClampProblem_NeedsHalfOfEachAxisOnScreen(float x, float y, bool ok)
    {
        Assert.Equal(ok, E2eUiChecks.ClampProblem(W(x, y)) == null);
    }

    [Fact]
    public void VisibleFraction_PerAxis()
    {
        Assert.Equal(new Vector2(0.25f, 1f), W(1820, 0).VisibleFraction);
    }

    // ── OmniVoice steps group (R2b) ──────────────────────────────────────────

    private static OwnedWindowText G(string text, float y, float h = 20, bool inClip = true, bool wraps = false, float drawH = 0,
        float nodeWidth = 300, float drawWidth = 120) =>
        new(text, nodeWidth, drawWidth, wraps, 10, y, h, drawH == 0 ? h : drawH, inClip);

    private const string Caption = "OmniVoice: diffusion steps";
    private const string Selected = "16 - recommended";
    private const string Status = "Running with 16 diffusion steps";
    private static bool Header(string t) => t.StartsWith("[-] ", System.StringComparison.Ordinal) || t.StartsWith("[+] ", System.StringComparison.Ordinal);

    [Fact]
    public void OptionGroupProblem_GroupInFullAndNothingBelowCut_IsNull()
    {
        IReadOnlyList<OwnedWindowText> texts = [G("[-] EchokrauTTS local instance", 0, inClip: false), G(Caption, 100), G(Selected, 122),
            G(Status, 146), G("Install", 170), G("[+] Other section", 400, inClip: false)];

        Assert.Null(E2eUiChecks.OptionGroupProblem(texts, [Caption, Selected, Status], ["Running with 8 diffusion steps"], Header));
    }

    [Fact]
    public void OptionGroupProblem_MissingStatus_AndForbiddenStatusShown_AreNamed()
    {
        IReadOnlyList<OwnedWindowText> texts = [G(Caption, 100), G(Selected, 122), G("Running with 8 diffusion steps", 146)];

        var problem = E2eUiChecks.OptionGroupProblem(texts, [Caption, Selected, Status], ["Running with 8 diffusion steps"], Header);

        Assert.Equal("'Running with 16 diffusion steps' not shown; 'Running with 8 diffusion steps' shown", problem);
    }

    [Fact]
    public void OptionGroupProblem_TwoLineStatusInOneLineNode_IsCutVertically()
    {
        IReadOnlyList<OwnedWindowText> texts = [G(Caption, 100), G(Selected, 122), G(Status, 146, h: 20, wraps: true, drawH: 40)];

        var problem = E2eUiChecks.OptionGroupProblem(texts, [Caption, Selected, Status], [], Header);

        Assert.Equal($"'{Status}' cut off (40 px high text in 20 px)", problem);
    }

    [Fact]
    public void OptionGroupProblem_StatusOverlappingTheNextRow_IsNamedWithBothPlaces()
    {
        IReadOnlyList<OwnedWindowText> texts = [G(Caption, 100), G(Selected, 122), G(Status, 146, h: 40), G("Install", 170)];

        var problem = E2eUiChecks.OptionGroupProblem(texts, [Caption, Selected, Status], [], Header);

        Assert.Equal($"'{Status}' at (10,146) 300x40 overlaps 'Install' at (10,170) 300x20", problem);
    }

    [Fact]
    public void OptionGroupProblem_SameTextTwiceAtOnePlace_CountsAsOverlap()
    {
        // A stale node under a fresh one: equal records, told apart by index only.
        IReadOnlyList<OwnedWindowText> texts = [G(Caption, 100), G(Selected, 122), G(Selected, 122)];

        var problem = E2eUiChecks.OptionGroupProblem(texts, [Caption, Selected], [], Header);

        Assert.Equal($"'{Selected}' at (10,122) 300x20 overlaps '{Selected}' at (10,122) 300x20", problem);
    }

    [Fact]
    public void OptionGroupProblem_TextBelowOutsideTheScrollArea_IsNamed_TextsAfterTheNextHeaderAreNot()
    {
        IReadOnlyList<OwnedWindowText> texts = [G(Caption, 100), G(Selected, 122), G("Start", 300, inClip: false),
            G("[+] Remote", 330, inClip: false), G("URL", 360, inClip: false)];

        var problem = E2eUiChecks.OptionGroupProblem(texts, [Caption, Selected], [], Header);

        Assert.Equal("'Start' at (10,300) 300x20 below the options outside the visible area", problem);
    }

    [Fact]
    public void OptionGroupProblem_GroupItselfOutsideTheScrollArea_IsNamed()
    {
        IReadOnlyList<OwnedWindowText> texts = [G(Caption, 100), G(Selected, 122, inClip: false)];

        var problem = E2eUiChecks.OptionGroupProblem(texts, [Caption, Selected], [], Header);

        Assert.Equal($"'{Selected}' at (10,122) 300x20 outside the visible area", problem);
    }

    private static readonly IReadOnlyList<string> Steps = ["8 - fastest", "16 - recommended", "32 - slowest"];

    [Fact]
    public void FullDropdownProblem_AllThreeOptionsInside_IsNull()
    {
        IReadOnlyList<OwnedWindowText> closed = [G(Selected, 100)];
        IReadOnlyList<OwnedWindowText> open = [G(Selected, 100), G("8 - fastest", 124), G(Selected, 148), G("32 - slowest", 172)];

        Assert.Null(E2eUiChecks.FullDropdownProblem(closed, open, Steps, Selected));
    }

    [Fact]
    public void FullDropdownProblem_OnlyTwoOptionsShown_NamesTheCountAndTheMissingOne()
    {
        IReadOnlyList<OwnedWindowText> closed = [G(Selected, 100)];
        IReadOnlyList<OwnedWindowText> open = [G(Selected, 100), G("8 - fastest", 124), G(Selected, 148)];

        Assert.Equal("2 of 3 options shown, missing '32 - slowest'", E2eUiChecks.FullDropdownProblem(closed, open, Steps, Selected));
    }

    // Measured in game (DE wizard, 2026-12-04): the long first label came back shortened by the ellipsis flag.
    [Theory]
    [InlineData("8 - fas...")]
    [InlineData("8 - fas…")]
    public void FullDropdownProblem_OptionShortenedWithAnEllipsis_NamesWhatItWasCutTo(string shortened)
    {
        IReadOnlyList<OwnedWindowText> closed = [G(Selected, 100)];
        IReadOnlyList<OwnedWindowText> open = [G(Selected, 100), G(shortened, 124), G(Selected, 148), G("32 - slowest", 172)];

        Assert.Equal($"options '{Selected}' | '32 - slowest' != expected '8 - fastest' | '{Selected}'; "
                     + $"2 of 3 options shown, missing '8 - fastest' (cut to '{shortened}')",
            E2eUiChecks.FullDropdownProblem(closed, open, Steps, Selected));
    }

    [Fact]
    public void FullDropdownProblem_OptionBelowThePanel_IsOutsideTheVisibleArea()
    {
        IReadOnlyList<OwnedWindowText> closed = [G(Selected, 100)];
        IReadOnlyList<OwnedWindowText> open = [G(Selected, 100), G("8 - fastest", 124), G(Selected, 148), G("32 - slowest", 172, inClip: false)];

        Assert.Equal("option '32 - slowest' outside the visible area", E2eUiChecks.FullDropdownProblem(closed, open, Steps, Selected));
    }

    // ── mixed state 2: no restart ───────────────────────────────────────────

    private static Echotools.Logging.DataClasses.LogMessage Log(Echotools.Logging.Enums.LogType type, string message) =>
        new() { Type = type, Message = message, Method = "m", EventId = new Echotools.Logging.DataClasses.EchoEventId(0, Echotools.Logging.Enums.TextSource.Backend) };

    [Fact]
    public void NoRestartProblems_InfoNotRestarting_NoStartNoModeLine_IsEmpty()
    {
        var added = new[] { Log(Echotools.Logging.Enums.LogType.Info, "OmniVoice steps set to 8; not restarting: installer ELI-1.3.3.0 (remote ELI-1.3.3.0) does not pass it before 1.3.4.0") };

        Assert.Empty(E2eUiChecks.NoRestartProblems(added, 8, sawStarting: false, sawStopped: false, newModeLines: 0));
    }

    [Fact]
    public void NoRestartProblems_RestartLogged_NamesTheEntryAndEverySignal()
    {
        var added = new[] { Log(Echotools.Logging.Enums.LogType.Info, "OmniVoice steps set to 8") };

        var problems = E2eUiChecks.NoRestartProblems(added, 8, sawStarting: true, sawStopped: true, newModeLines: 1);

        Assert.Equal(["log says 'OmniVoice steps set to 8' instead of 'not restarting'", "engine was starting (restarted)",
            "engine was not running for a moment", "1 new installer Mode line(s) (restarted)"], problems);
    }

    [Fact]
    public void NoRestartProblems_OtherTargetsEntry_DoesNotCount()
    {
        var added = new[] { Log(Echotools.Logging.Enums.LogType.Info, "OmniVoice steps set to 32; not restarting: installer old") };

        Assert.Equal(["no log entry 'OmniVoice steps set to 8; not restarting'"],
            E2eUiChecks.NoRestartProblems(added, 8, false, false, 0));
    }

    // -- recycled list walk --

    [Fact]
    public void ListScrollProblem_CorrectWalk_IsNull()
    {
        Assert.Null(E2eUiChecks.ListScrollProblem(150, 101, 140, 10, 0, lastNameShown: true, firstNameShownAtEnd: false));
    }

    [Fact]
    public void ListScrollProblem_ListShorterThanTheView_IsNull()
    {
        Assert.Null(E2eUiChecks.ListScrollProblem(5, 5, 0, 5, 0, lastNameShown: true, firstNameShownAtEnd: true));
    }

    [Fact]
    public void ListScrollProblem_TooFewRows_IsNamed()
    {
        Assert.Equal("counts 50 rows, expected at least 101",
            E2eUiChecks.ListScrollProblem(50, 101, 40, 10, 0, lastNameShown: true, firstNameShownAtEnd: false));
    }

    [Theory]
    [InlineData(139)]
    [InlineData(141)]
    [InlineData(0)]
    public void ListScrollProblem_EndNotOnTheLastRows_IsNamed(int firstAtEnd)
    {
        Assert.Equal($"at the end the first visible row is {firstAtEnd}, expected 140 (150 rows, 10 visible)",
            E2eUiChecks.ListScrollProblem(150, 101, firstAtEnd, 10, 0, lastNameShown: true, firstNameShownAtEnd: false));
    }

    [Fact]
    public void ListScrollProblem_NotBackAtTheStart_IsNamed()
    {
        Assert.Equal("back at the start the first visible row is 3",
            E2eUiChecks.ListScrollProblem(150, 101, 140, 10, 3, lastNameShown: true, firstNameShownAtEnd: false));
    }

    [Fact]
    public void ListScrollProblem_LastNameMissingAtTheEnd_IsNamed()
    {
        Assert.Equal("the last row's name is not shown at the end",
            E2eUiChecks.ListScrollProblem(150, 101, 140, 10, 0, lastNameShown: false, firstNameShownAtEnd: false));
    }

    [Fact]
    public void ListScrollProblem_FirstNameStillShownAtTheEnd_IsNamed()
    {
        Assert.Equal("the first row's name is still shown at the end",
            E2eUiChecks.ListScrollProblem(150, 101, 140, 10, 0, lastNameShown: true, firstNameShownAtEnd: true));
    }

    [Fact]
    public void ShowsName_NarratorLabel_CountsAsTheName()
    {
        Assert.True(E2eUiChecks.ShowsName([T("Other"), T("Abc (Narrator)")], "Abc"));
    }

    [Fact]
    public void ShowsName_ExactName_Counts()
    {
        Assert.True(E2eUiChecks.ShowsName([T("Abc")], "Abc"));
    }

    [Fact]
    public void ShowsName_LongerNameWithTheSamePrefix_DoesNotCount()
    {
        Assert.False(E2eUiChecks.ShowsName([T("Abcd"), T("Abcd (Narrator)")], "Abc"));
    }

    [Fact]
    public void ListScrollProblem_WithoutNames_JudgesOnlyTheRows()
    {
        Assert.Null(E2eUiChecks.ListScrollProblem(40, 1, 22, 18, 0));
        Assert.Equal("at the end the first visible row is 10, expected 22 (40 rows, 18 visible); back at the start the first visible row is 4",
            E2eUiChecks.ListScrollProblem(40, 1, 10, 18, 4));
        Assert.Equal("counts 0 rows, expected at least 1", E2eUiChecks.ListScrollProblem(0, 1, 0, 0, 0));
    }

    /// <summary>The text-view popup: window label, title line and body lines (verbatim) at <paramref name="y"/> 40, 60, ...</summary>
    private static OwnedWindowState Popup(string title, params string[] body)
    {
        var texts = new List<OwnedWindowText> { new("Full text", 200, 50, false, 0, 0), new("Close", 80, 30, false, 0, 500) };
        texts.Add(new OwnedWindowText(title, 500, 100, false, 10, 20, Verbatim: true));
        // Listed bottom-up: the lines are read by their place on the screen.
        for (var i = body.Length - 1; i >= 0; i--)
            texts.Add(new OwnedWindowText(body[i], 500, 100, true, 10, 40 + i * 20, Verbatim: true));
        return new OwnedWindowState("EKTextView", true, true, Vector2.Zero, new Vector2(600, 500), new Vector2(1920, 1080), texts);
    }

    [Fact]
    public void FullTextLines_BodyTopToBottom_WithoutTitleAndLabels()
    {
        Assert.Equal(["first", "second"], E2eUiChecks.FullTextLines(Popup("Title", "first", "second")));
    }

    [Fact]
    public void FullTextProblem_StoredTextShown_IsNull()
    {
        Assert.Null(E2eUiChecks.FullTextProblem(Popup("Npc", "Echokraut Selftest 001 line 001."), "Echokraut Selftest 001 line 001."));
        Assert.Null(E2eUiChecks.FullTextProblem(Popup("Npc", "a", "b"), "a\r\nb"));
    }

    [Fact]
    public void FullTextProblem_OtherText_NamesBoth()
    {
        Assert.Equal("the full-text window shows '[Game voice] a' instead of 'a'",
            E2eUiChecks.FullTextProblem(Popup("Npc", "[Game voice] a"), "a"));
    }

    [Fact]
    public void FullTextProblem_PopupClosedOrMissing_IsNamed()
    {
        var closed = Popup("Npc", "a") with { IsOpen = false };

        Assert.Equal("the full-text window did not open", E2eUiChecks.FullTextProblem(closed, "a"));
        Assert.Equal("the full-text window did not open", E2eUiChecks.FullTextProblem(null, "a"));
    }

    [Theory]
    [InlineData("10:15:02  OnUpdate")]
    [InlineData("10:15:02  OnUpdate  [42]")]
    [InlineData("23:59:59  -")]
    public void LogEntryTextProblem_TimeTitleAndMessage_IsNull(string head)
    {
        Assert.Null(E2eUiChecks.LogEntryTextProblem(Popup("OnUpdate", head, "Voice ready.")));
    }

    [Theory]
    [InlineData("OnUpdate", "first line 'OnUpdate' is not 'HH:mm:ss  Title'")]
    [InlineData("10:15:02  ", "first line '10:15:02  ' is not 'HH:mm:ss  Title'")]
    [InlineData("1:15:02  OnUpdate", "first line '1:15:02  OnUpdate' is not 'HH:mm:ss  Title'")]
    public void LogEntryTextProblem_FirstLineWithoutTimeOrTitle_IsNamed(string head, string expected)
    {
        Assert.Equal(expected, E2eUiChecks.LogEntryTextProblem(Popup("OnUpdate", head, "Voice ready.")));
    }

    [Fact]
    public void LogEntryTextProblem_NoMessageLine_IsNamed()
    {
        Assert.Equal("no message line below the first one", E2eUiChecks.LogEntryTextProblem(Popup("m", "10:15:02  m")));
        Assert.Equal("no message line below the first one", E2eUiChecks.LogEntryTextProblem(Popup("m", "10:15:02  m", "  ")));
    }

    [Fact]
    public void LogEntryTextProblem_NotOpenOrEmpty_IsNamed()
    {
        Assert.Equal("the full-text window did not open", E2eUiChecks.LogEntryTextProblem(null));
        Assert.Equal("the full-text window shows no text", E2eUiChecks.LogEntryTextProblem(Popup("m")));
    }
}
