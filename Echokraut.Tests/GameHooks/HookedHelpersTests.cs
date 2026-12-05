using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Echokraut.DataClasses;
using Echokraut.Services;
using Echokraut.Services.GameHooks;
using Echotools.Logging.Services;
using Moq;
using Xunit;

namespace Echokraut.Tests.GameHooks;

/// <summary>SoundHelper and AddonBubbleHelper load even when their hooks cannot be set up.</summary>
public class HookedHelpersTests
{
    private readonly GameHookStatus _status = new();

    private FakeGameHookFactory Factory() => FakeGameHookFactory.Create(_status, new Dictionary<string, nint>
    {
        [SoundHelper.LoadSoundFileSig] = 0x10,
        [SoundHelper.PlaySpecificSoundSig] = 0x20,
        [AddonBubbleHelper.OpenChatBubbleSig] = 0x30,
    });

    // Not disposed in the tests: its Dispose frees BASS, which has no native library on the test host.
    private AddonBubbleHelper Bubble(IGameHookFactory hooks) => new(
        new Mock<IVoiceMessageProcessor>().Object, new Mock<ICondition>().Object, new Mock<IClientState>().Object,
        new Mock<IObjectTable>().Object, hooks, new Mock<ILogService>().Object, new Configuration(),
        new Mock<ILuminaService>().Object, new Mock<ISoundHelper>().Object, new Mock<ILipSyncHelper>().Object);

    [Fact]
    public void SoundHelper_OneHookThrows_LoadsAndKeepsTheOther()
    {
        var factory = Factory();
        factory.CreateThrows[0x20] = new OutOfMemoryException("no buffer near the target");

        using var helper = new SoundHelper(new Mock<ILogService>().Object, factory);

        Assert.Equal(new[]
        {
            new GameHookState("LoadSoundFile", true, null),
            new GameHookState("PlaySpecificSound", false, "OutOfMemoryException: no buffer near the target"),
        }, _status.Hooks);
    }

    [Fact]
    public void SoundHelper_Dispose_DisposesOnlyTheHooksItHolds()
    {
        var factory = Factory();
        factory.CreateThrows[0x10] = new InvalidOperationException("x");
        var helper = new SoundHelper(new Mock<ILogService>().Object, factory);
        factory.Events.Clear();

        helper.Dispose();

        Assert.Equal(new[] { "dispose" }, factory.Events);
    }

    [Fact]
    public void AddonBubbleHelper_HookThrows_LoadsAndReportsIt()
    {
        var factory = Factory();
        factory.EnableThrows[0x30] = new InvalidOperationException("enable failed");

        Bubble(factory);

        Assert.Equal(new[] { new GameHookState("OpenChatBubble", false, "InvalidOperationException: enable failed") }, _status.Hooks);
    }

    [Fact]
    public void AddonBubbleHelper_SignatureMissing_LoadsAndReportsIt()
    {
        var factory = FakeGameHookFactory.Create(_status, new Dictionary<string, nint>());

        Bubble(factory);

        Assert.Equal(new[] { new GameHookState("OpenChatBubble", false, "signature not found") }, _status.Hooks);
    }
}
