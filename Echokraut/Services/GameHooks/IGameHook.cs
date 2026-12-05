using System;

namespace Echokraut.Services.GameHooks;

/// <summary>An enabled-or-not game function hook, behind a seam so helpers can be tested without Dalamud.</summary>
public interface IGameHook<out T> : IDisposable where T : Delegate
{
    /// <summary>The original game function; detours call it to keep the game's behaviour.</summary>
    T Original { get; }

    void Enable();
}
