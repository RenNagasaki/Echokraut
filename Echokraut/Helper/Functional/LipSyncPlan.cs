using System;
using System.Collections.Generic;

namespace Echokraut.Helper.Functional;

public readonly record struct LipSyncCandidate(IntPtr Address, string Name, uint BaseId, bool IsCharacter, bool IsVisible);

public enum VoiceAudibility { Silent, Audible, Ended }

public static class LipSyncPlan
{
    // Quests and cutscenes keep hidden copies of an NPC under the same name; animating one of
    // those leaves the visible NPC's mouth still. Idea from XivVoices (AGPL-3.0), commit a0bc6e7.
    public static IntPtr SelectTarget(IEnumerable<LipSyncCandidate> candidates, string? name, uint baseId)
    {
        IntPtr baseIdMatch = IntPtr.Zero;
        foreach (var c in candidates)
        {
            if (!c.IsCharacter || !c.IsVisible) continue;

            if (baseId != 0 && c.BaseId == baseId)
                baseIdMatch = c.Address;

            if (!string.IsNullOrEmpty(name) && c.Name == name)
                return c.Address;
        }
        return baseIdMatch;
    }
}

public enum GameLipsStep { Leave, Kick, DropKick }

public static class GameLipsHold
{
    public const ushort SpeakNormalLong = 631;

    // Ending a lips override stops the game's slot-7 animation, clearing the slot does not, so the
    // game's timeline is replaced by ours for one frame and dropped on the next.
    public static GameLipsStep Next(ushort lipsOverride, ushort lipsSlotTimeline, bool ownLipsRunning, bool kickPending)
    {
        if (ownLipsRunning) return GameLipsStep.Leave;
        if (kickPending && lipsOverride == SpeakNormalLong) return GameLipsStep.DropKick;
        if (lipsOverride != 0 || lipsSlotTimeline == 0) return GameLipsStep.Leave;
        return GameLipsStep.Kick;
    }
}
