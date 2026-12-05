using System.Collections.Generic;
using System.Linq;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

public class VoiceListViewTests
{
    private static EchokrautVoice Voice(string name, string? note = "", string? backendVoice = null)
        => new() { voiceName = name, Note = note!, BackendVoice = backendVoice ?? name + ".wav" };

    private static List<string> Names(IEnumerable<EchokrautVoice> voices) => voices.Select(v => v.VoiceName).ToList();

    private static readonly List<EchokrautVoice> Sample = new()
    {
        Voice("Mira", "calm elder"),
        Voice("Bert", "Gruff Pirate"),
        Voice("Dana", null),
        Voice("Karl", "young"),
    };

    [Fact]
    public void Filter_MatchesName()
        => Assert.Equal(new[] { "Karl" }, Names(VoiceListView.Filter(Sample, "kar")));

    [Fact]
    public void Filter_MatchesNote()
        => Assert.Equal(new[] { "Mira" }, Names(VoiceListView.Filter(Sample, "elder")));

    [Fact]
    public void Filter_IgnoresCaseInNameAndNote()
    {
        Assert.Equal(new[] { "Bert" }, Names(VoiceListView.Filter(Sample, "PIRATE")));
        Assert.Equal(new[] { "Dana" }, Names(VoiceListView.Filter(Sample, "DANA")));
    }

    [Fact]
    public void Filter_NullNoteCountsAsEmpty()
        => Assert.Equal(new[] { "Dana" }, Names(VoiceListView.Filter(new[] { Voice("Dana", null), Voice("Karl", null) }, "an")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Filter_NoTerm_ReturnsAllSortedByName(string? search)
        => Assert.Equal(new[] { "Bert", "Dana", "Karl", "Mira" }, Names(VoiceListView.Filter(Sample, search)));

    [Fact]
    public void Filter_NoMatch_ReturnsEmpty()
        => Assert.Equal(new string[0], Names(VoiceListView.Filter(Sample, "zzz")));

    [Fact]
    public void Filter_ResultSortedByName()
    {
        var voices = new[] { Voice("Mira", "x"), Voice("Bert", "x"), Voice("Karl", "y"), Voice("Dana", "x") };

        Assert.Equal(new[] { "Bert", "Dana", "Mira" }, Names(VoiceListView.Filter(voices, "x")));
    }

    [Fact]
    public void Label_NarratorKey_MarksExactlyThatVoice()
    {
        var narrator = Voice("Mira", backendVoice: "Narrator.wav");
        var other = Voice("Bert", backendVoice: "Bert.wav");

        Assert.Equal("Mira (Erzaehler)", VoiceListView.Label(narrator, "Narrator.wav", "Erzaehler"));
        Assert.Equal("Bert", VoiceListView.Label(other, "Narrator.wav", "Erzaehler"));
    }

    [Fact]
    public void Label_EmptyNarratorKey_MarksNobody()
    {
        var keyless = Voice("Mira", backendVoice: "");

        Assert.Equal("Mira", VoiceListView.Label(keyless, "", "Narrator"));
    }

    [Theory]
    [InlineData(0f, 0)]
    [InlineData(1.0f, 100)]
    [InlineData(2.0f, 200)]
    [InlineData(0.29f, 29)]
    [InlineData(0.57f, 57)]
    [InlineData(2.5f, 200)]
    [InlineData(-0.1f, 0)]
    public void ToSlider_RoundsAndClamps(float volume, int expected)
        => Assert.Equal(expected, VoiceListView.ToSlider(volume));

    [Fact]
    public void FromSlider_DividesByHundred()
        => Assert.Equal(1.5f, VoiceListView.FromSlider(150));

    [Theory]
    [InlineData(0, 100, 10, 0)]
    [InlineData(90, 100, 10, 90)]
    [InlineData(95, 100, 10, 90)]
    [InlineData(5, 3, 10, 0)]
    [InlineData(-1, 100, 10, 0)]
    public void ClampFirstRow_KeepsTheLastPageFull(int first, int total, int capacity, int expected)
        => Assert.Equal(expected, VoiceListView.ClampFirstRow(first, total, capacity));
}
