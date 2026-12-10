using Echokraut.Services.SelfTest.E2e;
using Echokraut.Services.SelfTest.E2e.Stages;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

public class BubbleWaitStageTests
{
    [Theory]
    [InlineData("Ul'dahn Merchant", null)]
    [InlineData("", "the bubble line has no speaker name ('')")]
    [InlineData("  ", "the bubble line has no speaker name ('  ')")]
    [InlineData(null, "the bubble line has no speaker name ('')")]
    [InlineData("???", "the bubble line has no speaker name ('???')")]
    public void Judge_NeedsASpeakerName(string? speaker, string? expected) =>
        Assert.Equal(expected, BubbleWaitStage.Judge(speaker));

    [Fact]
    public void Stage_IsOptIn_OnlyWhenListed()
    {
        var stage = new BubbleWaitStage(new(), new Moq.Mock<Echokraut.Services.Queue.IVoiceMessageQueue>().Object);
        Assert.False(stage.IsIn(new E2eRequest("r", "E:\\EkE2E", E2eRequest.AllEngines, null, null)));
        Assert.True(stage.IsIn(new E2eRequest("r", "E:\\EkE2E", E2eRequest.AllEngines, null, ["first-time", "bubble-wait"])));
    }
}
