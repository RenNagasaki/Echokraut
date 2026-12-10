using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

public class ListLayoutSignatureTests
{
    private static int Sig(params (bool, float)[] children) => ListLayoutSignature.Of(children);

    [Fact]
    public void SameVisibilityAndHeights_SameSignature()
    {
        Assert.Equal(Sig((true, 20), (false, 30), (true, 24)), Sig((true, 20), (false, 30), (true, 24)));
    }

    [Fact]
    public void AChildShown_ChangesIt()
    {
        Assert.NotEqual(Sig((true, 20), (false, 30), (true, 24)), Sig((true, 20), (true, 30), (true, 24)));
    }

    [Fact]
    public void AVisibleChildGrowing_ChangesIt()
    {
        Assert.NotEqual(Sig((true, 20), (true, 17)), Sig((true, 20), (true, 34)));
    }

    [Fact]
    public void AHiddenChildResized_KeepsIt()
    {
        Assert.Equal(Sig((true, 20), (false, 17)), Sig((true, 20), (false, 34)));
    }

    [Fact]
    public void Empty_IsStable()
    {
        Assert.Equal(Sig(), Sig());
    }
}
