using System.Collections.Generic;

namespace Echokraut.Services.GameHooks;

/// <summary>Which game hooks of this plugin load run (self-test check <c>game-hooks</c>).</summary>
public interface IGameHookStatus
{
    /// <summary>One entry per hook name in the order they were first recorded.</summary>
    IReadOnlyList<GameHookState> Hooks { get; }

    /// <summary>Records the state of a hook; a later state of the same name replaces the earlier one.</summary>
    void Record(GameHookState state);
}
