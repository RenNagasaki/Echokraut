using System;
using Dalamud.Hooking;

namespace Echokraut.Services.GameHooks;

/// <summary><see cref="IGameHook{T}"/> over Dalamud's <see cref="Hook{T}"/>.</summary>
public sealed class DalamudGameHook<T> : IGameHook<T> where T : Delegate
{
    private readonly Hook<T> _hook;

    public DalamudGameHook(Hook<T> hook) => _hook = hook ?? throw new ArgumentNullException(nameof(hook));

    public T Original => _hook.Original;

    public void Enable() => _hook.Enable();

    public void Dispose() => _hook.Dispose();
}
