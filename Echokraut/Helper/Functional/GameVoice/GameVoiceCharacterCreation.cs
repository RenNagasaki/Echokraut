using Echokraut.DataClasses;
using Echokraut.Services;

namespace Echokraut.Helper.Functional.GameVoice;

/// <summary>Creates an own game-voice character from a <see cref="GameVoiceNpcEditPlan"/> (NPC edit button, take over).</summary>
public static class GameVoiceCharacterCreation
{
    /// <summary>
    /// <c>Create(DisplayName)</c>, then the plan's ops in order. Returns the created id (null when nothing was created)
    /// and the first refusal; a refused op does not stop the ones after it.
    /// </summary>
    public static (string? CreatedId, GameVoiceCharacterOpError Error) Apply(IGameVoiceCharacterService characters, GameVoiceNpcEditPlan plan)
    {
        var created = characters.Apply(GameVoiceCharacterOp.Create(plan.DisplayName));
        if (created.CreatedId is not { } id) return (null, created.Error);
        var error = GameVoiceCharacterOpError.None;
        foreach (var op in plan.OpsFor(id))
        {
            var result = characters.Apply(op);
            if (!result.Success && error == GameVoiceCharacterOpError.None) error = result.Error;
        }
        return (id, error);
    }
}
