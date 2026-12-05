using System;
using System.Collections.Generic;

namespace Echokraut.Services.GameHooks;

public sealed class GameHookStatus : IGameHookStatus
{
    private readonly object _lock = new();
    private readonly List<GameHookState> _hooks = new();

    public IReadOnlyList<GameHookState> Hooks
    {
        get { lock (_lock) return _hooks.ToArray(); }
    }

    public void Record(GameHookState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_lock)
        {
            var index = _hooks.FindIndex(h => h.Name == state.Name);
            if (index >= 0) _hooks[index] = state;
            else _hooks.Add(state);
        }
    }
}
