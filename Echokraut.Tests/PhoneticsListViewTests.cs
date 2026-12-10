using System.Collections.Generic;
using System.Linq;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

public class PhoneticsListViewTests
{
    private static readonly List<PhoneticCorrection> Sample = new()
    {
        new("Ul'dah", "Ool-dah"),
        new("Gridania", "Gri-dah-nia"),
        new("Limsa", "Lim-sah"),
    };

    private static List<string> Originals(IEnumerable<PhoneticCorrection> list) => list.Select(c => c.OriginalText).ToList();

    [Fact]
    public void Filter_ByOriginal()
        => Assert.Equal(new[] { "Limsa" }, Originals(PhoneticsListView.Filter(Sample, "lims", "")));

    [Fact]
    public void Filter_ByCorrected()
        => Assert.Equal(new[] { "Ul'dah" }, Originals(PhoneticsListView.Filter(Sample, null, "ool")));

    [Fact]
    public void Filter_BothMustMatch()
    {
        Assert.Equal(new[] { "Gridania" }, Originals(PhoneticsListView.Filter(Sample, "a", "nia")));
        Assert.Empty(PhoneticsListView.Filter(Sample, "Limsa", "nia"));
    }

    [Fact]
    public void Filter_IgnoresCase()
        => Assert.Equal(new[] { "Gridania" }, Originals(PhoneticsListView.Filter(Sample, "GRIDANIA", "DAH-NIA")));

    [Fact]
    public void Filter_TrimsAndTreatsWhitespaceAsNoFilter()
    {
        Assert.Equal(new[] { "Gridania", "Limsa", "Ul'dah" }, Originals(PhoneticsListView.Filter(Sample, "   ", "\t")));
        Assert.Equal(new[] { "Limsa" }, Originals(PhoneticsListView.Filter(Sample, "  limsa ", "")));
    }

    [Fact]
    public void Filter_NoMatch_ReturnsEmpty()
        => Assert.Empty(PhoneticsListView.Filter(Sample, "Ishgard", ""));

    [Fact]
    public void Filter_EmptySource_ReturnsEmpty()
        => Assert.Empty(PhoneticsListView.Filter(new List<PhoneticCorrection>(), "", ""));

    [Fact]
    public void Filter_SortsByOriginalIgnoringCase()
    {
        var mixed = new List<PhoneticCorrection> { new("b", "x"), new("A", "y"), new("a2", "z") };
        Assert.Equal(new[] { "A", "a2", "b" }, Originals(PhoneticsListView.Filter(mixed, "", "")));
    }
}
