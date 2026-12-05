using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Echokraut.Services.GameHooks;
using Echotools.Logging.Services;
using Moq;
using Xunit;

namespace Echokraut.Tests.GameHooks;

public class GameHookFactoryTests
{
    private delegate nint TestDelegate(nint a);

    private const string Sig = "48 89 5C 24";
    private readonly GameHookStatus _status = new();
    private readonly List<string> _assigned = new();

    private static nint Detour(nint a) => a;

    private Action<IGameHook<TestDelegate>?> Assign(List<string> events) =>
        h => { _assigned.Add(h == null ? "null" : "hook"); events.Add(h == null ? "assign null" : "assign"); };

    [Fact]
    public void Success_AssignsBeforeEnable_AndRecordsActive()
    {
        var factory = FakeGameHookFactory.Create(_status, new Dictionary<string, nint> { [Sig] = 0x10 });

        Assert.True(factory.TryCreate<TestDelegate>("Test", Sig, Detour, Assign(factory.Events)));

        Assert.Equal(new[] { "create 16", "assign", "enable" }, factory.Events);
        Assert.Equal(new[] { new GameHookState("Test", true, null) }, _status.Hooks);
    }

    [Fact]
    public void EnableThrows_DisposesTheHook_ClearsTheField_AndRecordsTheReason()
    {
        var factory = FakeGameHookFactory.Create(_status, new Dictionary<string, nint> { [Sig] = 0x10 });
        factory.EnableThrows[0x10] = new InvalidOperationException("enable failed");

        Assert.False(factory.TryCreate<TestDelegate>("Test", Sig, Detour, Assign(factory.Events)));

        Assert.Equal(new[] { "create 16", "assign", "enable", "assign null", "dispose" }, factory.Events);
        Assert.Equal(new[] { new GameHookState("Test", false, "InvalidOperationException: enable failed") }, _status.Hooks);
    }

    [Fact]
    public void SignatureMissing_RecordsSignatureNotFound_AndNeverAssigns()
    {
        var factory = FakeGameHookFactory.Create(_status, new Dictionary<string, nint>());

        Assert.False(factory.TryCreate<TestDelegate>("Test", Sig, Detour, Assign(factory.Events)));

        Assert.Empty(_assigned);
        Assert.Equal(new[] { new GameHookState("Test", false, "signature not found") }, _status.Hooks);
    }

    [Fact]
    public void DalamudHookCreationThrows_IsCaught_AndRecorded()
    {
        nint address = 0x20;
        var scanner = new Mock<ISigScanner>();
        scanner.Setup(s => s.TryScanText(Sig, out address)).Returns(true);
        var interop = new Mock<IGameInteropProvider>();
        interop.Setup(i => i.HookFromAddress(It.IsAny<nint>(), It.IsAny<TestDelegate>(), It.IsAny<IGameInteropProvider.HookBackend>()))
            .Throws(new OutOfMemoryException("Unable to allocate buffer near the target"));
        var factory = new GameHookFactory(new Mock<ILogService>().Object, scanner.Object, interop.Object, _status);

        Assert.False(factory.TryCreate<TestDelegate>("Test", Sig, Detour, h => _assigned.Add(h == null ? "null" : "hook")));

        Assert.Equal(new[] { "null" }, _assigned);
        Assert.Equal(new[] { new GameHookState("Test", false, "OutOfMemoryException: Unable to allocate buffer near the target") }, _status.Hooks);
    }

    [Fact]
    public void Status_LaterStateOfTheSameName_ReplacesTheEarlierOne()
    {
        _status.Record(new GameHookState("A", true, null));
        _status.Record(new GameHookState("B", true, null));
        _status.Record(new GameHookState("A", false, "x"));

        Assert.Equal(new[] { new GameHookState("A", false, "x"), new GameHookState("B", true, null) }, _status.Hooks);
    }
}
