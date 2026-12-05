using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

public class RecycledListMathTests
{
    [Theory]
    [InlineData(0, 100, 10, 0)]
    [InlineData(90, 100, 10, 90)]
    [InlineData(95, 100, 10, 90)]
    [InlineData(5, 3, 10, 0)]
    [InlineData(-1, 100, 10, 0)]
    public void ClampFirstRow_KeepsTheLastPageFull(int first, int total, int capacity, int expected)
        => Assert.Equal(expected, RecycledListMath.ClampFirstRow(first, total, capacity));

    [Theory]
    [InlineData(500f, 28f, 0f, 17)]
    [InlineData(0f, 28f, 0f, 0)]
    [InlineData(500f, 28f, 2f, 16)]
    [InlineData(27f, 28f, 0f, 0)]
    [InlineData(28f, 28f, 0f, 1)]
    [InlineData(-10f, 28f, 0f, 0)]
    [InlineData(500f, 0f, 0f, 0)]
    public void Capacity_CountsWholeRowsIncludingSpacing(float listHeight, float itemHeight, float spacing, int expected)
        => Assert.Equal(expected, RecycledListMath.Capacity(listHeight, itemHeight, spacing));
}
