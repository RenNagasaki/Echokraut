using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

public class GameVoiceIndexHintTests
{
    [Theory]
    [InlineData(-1, true, "")]
    [InlineData(-2, true, "")]
    [InlineData(5, false, "")]
    [InlineData(0, true, GameVoiceIndexHint.AllCurrent)]
    [InlineData(670, true, "670 voiced speaker(s) without a current index (new game patch or first run).")]
    public void Text_UnknownOrOff_IsEmpty_ElseCountsOrAllCurrent(int outdated, bool enabled, string expected) =>
        Assert.Equal(expected, GameVoiceIndexHint.Text(outdated, enabled));

    [Fact]
    public void BothTexts_AreTranslated()
    {
        LocAssert.Translated([GameVoiceIndexHint.AllCurrent, GameVoiceIndexHint.OutdatedFormat]);
    }
}
