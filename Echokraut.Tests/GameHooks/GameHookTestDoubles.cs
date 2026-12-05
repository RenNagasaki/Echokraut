using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Echokraut.Services.GameHooks;
using Echotools.Logging.Services;
using Moq;

namespace Echokraut.Tests.GameHooks;

/// <summary>A hook that records what happened to it; <see cref="EnableThrows"/> simulates a failing enable.</summary>
internal sealed class FakeGameHook<T> : IGameHook<T> where T : Delegate
{
    private readonly List<string> _events;

    public FakeGameHook(List<string> events, Exception? enableThrows)
    {
        _events = events;
        EnableThrows = enableThrows;
    }

    public Exception? EnableThrows { get; }
    public T Original => throw new NotSupportedException("no game function in tests");

    public void Enable()
    {
        _events.Add("enable");
        if (EnableThrows != null) throw EnableThrows;
    }

    public void Dispose() => _events.Add("dispose");
}

/// <summary>
/// <see cref="GameHookFactory"/> with fake hooks instead of Dalamud ones. Signatures resolve to addresses through
/// <see cref="Addresses"/> (missing = not found); <see cref="CreateThrows"/> and <see cref="EnableThrows"/> are per address.
/// </summary>
internal sealed class FakeGameHookFactory : GameHookFactory
{
    public Dictionary<nint, Exception> CreateThrows { get; } = new();
    public Dictionary<nint, Exception> EnableThrows { get; } = new();
    public List<string> Events { get; } = new();

    private FakeGameHookFactory(Mock<ISigScanner> scanner, IGameHookStatus status)
        : base(new Mock<ILogService>().Object, scanner.Object, new Mock<IGameInteropProvider>().Object, status)
    {
    }

    public static FakeGameHookFactory Create(IGameHookStatus status, IReadOnlyDictionary<string, nint> addresses)
    {
        var scanner = new Mock<ISigScanner>();
        foreach (var (signature, address) in addresses)
        {
            var found = address;
            scanner.Setup(s => s.TryScanText(signature, out found)).Returns(true);
        }
        return new FakeGameHookFactory(scanner, status);
    }

    protected override IGameHook<T> CreateHook<T>(nint address, T detour)
    {
        Events.Add($"create {address}");
        if (CreateThrows.TryGetValue(address, out var ex)) throw ex;
        return new FakeGameHook<T>(Events, EnableThrows.GetValueOrDefault(address));
    }
}
