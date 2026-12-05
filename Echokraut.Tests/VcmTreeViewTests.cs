using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Dalamud.Game.ClientState.Objects.Enums;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Windows.Native;
using Xunit;

namespace Echokraut.Tests;

public class VcmTreeViewTests
{
    private static NpcMapData Npc(string name, ClientLanguage language = ClientLanguage.English)
        => new(ObjectKind.EventNpc) { Name = name, Language = language };

    private static List<string> Names(IEnumerable<NpcMapData> npcs) => npcs.Select(n => n.Name).ToList();

    private static readonly List<NpcMapData> Sample = new()
    {
        Npc("Thancred"),
        Npc("alphinaud"),
        Npc("Y'shtola"),
        Npc("Alisaie"),
        Npc("Tataru", ClientLanguage.German),
    };

    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Filter_KeepsOnlyTheLanguage()
        => Assert.Equal(new[] { "Tataru" }, Names(VcmTreeView.Filter(Sample, ClientLanguage.German, null)));

    [Fact]
    public void Filter_SearchIgnoresCase()
        => Assert.Equal(new[] { "Alisaie", "alphinaud" }, Names(VcmTreeView.Filter(Sample, ClientLanguage.English, "AL")));

    [Fact]
    public void Filter_SearchIsTrimmed()
        => Assert.Equal(new[] { "Thancred" }, Names(VcmTreeView.Filter(Sample, ClientLanguage.English, "  than ")));

    [Fact]
    public void Filter_SortsCaseInsensitive()
        => Assert.Equal(new[] { "Alisaie", "alphinaud", "Thancred", "Y'shtola" },
            Names(VcmTreeView.Filter(Sample, ClientLanguage.English, "")));

    [Fact]
    public void Filter_NoMatchIsEmpty()
        => Assert.Empty(VcmTreeView.Filter(Sample, ClientLanguage.English, "zenos"));

    [Fact]
    public void IsDue_NothingPending_False()
        => Assert.False(VcmTreeView.IsDue(null, T0.AddSeconds(10), VcmTreeView.SearchDelay));

    [Fact]
    public void IsDue_BeforeTheDelay_False()
        => Assert.False(VcmTreeView.IsDue(T0, T0.AddMilliseconds(249), VcmTreeView.SearchDelay));

    [Fact]
    public void IsDue_AtTheDelay_True()
        => Assert.True(VcmTreeView.IsDue(T0, T0.AddMilliseconds(250), VcmTreeView.SearchDelay));

    [Fact]
    public void RefreshDelay_Is500Ms()
        => Assert.False(VcmTreeView.IsDue(T0, T0.AddMilliseconds(499), VcmTreeView.RefreshDelay));

    [Fact]
    public void ScrollOffset_FirstHeader_IsOnePixel()
        => Assert.Equal(1f, VcmTreeView.ScrollOffset(new[] { 3, 0, 5 }, 0, 28f, 40f, 2f));

    [Fact]
    public void ScrollOffset_CountsHeadersAndEntriesAbove()
        => Assert.Equal((30f + 3 * 42f) + 30f + 1f, VcmTreeView.ScrollOffset(new[] { 3, 0, 5 }, 2, 28f, 40f, 2f));

    [Fact]
    public void ScrollOffset_BeyondTheEnd_IsTheLastHeader()
        => Assert.Equal((30f + 3 * 42f) + 30f + 1f, VcmTreeView.ScrollOffset(new[] { 3, 0, 5 }, int.MaxValue, 28f, 40f, 2f));

    [Fact]
    public void ScrollOffset_Negative_IsTheFirstHeader()
        => Assert.Equal(1f, VcmTreeView.ScrollOffset(new[] { 3, 0, 5 }, -4, 28f, 40f, 2f));

    [Fact]
    public void ScrollOffset_NoHeaders_IsZero()
        => Assert.Equal(0f, VcmTreeView.ScrollOffset(Array.Empty<int>(), 5, 28f, 40f, 2f));

    [Fact]
    public void ScrollOffset_RealTreeConstants()
        => Assert.Equal((30f + 2 * 43f) + (30f + 1 * 43f) + 1f,
            VcmTreeView.ScrollOffset(new[] { 2, 1, 4 }, 2, VcmTreeView.HeaderHeight, VoiceClipRowNode.ItemHeight, VcmTreeView.ItemSpacing));

    [Theory]
    [InlineData(-1, 5, 0)]
    [InlineData(0, 5, 0)]
    [InlineData(3, 5, 3)]
    [InlineData(4, 5, 4)]
    [InlineData(9, 5, 4)]
    [InlineData(2, 0, 0)]
    public void ClampFirstHeader_StaysInsideTheHeaders(int first, int headers, int expected)
        => Assert.Equal(expected, VcmTreeView.ClampFirstHeader(first, headers));
}
