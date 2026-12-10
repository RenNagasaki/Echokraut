using System;

namespace Echokraut.Services.GameHooks;

/// <summary>Creates game hooks without ever throwing: a hook that cannot be set up only switches off its feature.</summary>
public interface IGameHookFactory
{
    /// <summary>
    /// Scans <paramref name="signature"/>, hooks it with <paramref name="detour"/> and enables it. The hook is handed
    /// to <paramref name="assign"/> before it is enabled, so the detour never runs before the caller holds it; when
    /// enabling fails, <paramref name="assign"/> gets null again. Every outcome is recorded in <see cref="IGameHookStatus"/>.
    /// </summary>
    /// <returns>True when the hook is active.</returns>
    bool TryCreate<T>(string name, string signature, T detour, Action<IGameHook<T>?> assign) where T : Delegate;
}
