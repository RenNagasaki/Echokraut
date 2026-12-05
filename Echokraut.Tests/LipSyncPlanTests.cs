using System;
using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

public class LipSyncPlanTests
{
    private static LipSyncCandidate Npc(int addr, string name, uint baseId = 0, bool visible = true, bool character = true)
        => new((IntPtr)addr, name, baseId, character, visible);

    [Fact]
    public void SelectTarget_SkipsHiddenCopyWithSameName()
    {
        var target = LipSyncPlan.SelectTarget([Npc(1, "Alphinaud", visible: false), Npc(2, "Alphinaud")], "Alphinaud", 0);
        Assert.Equal((IntPtr)2, target);
    }

    [Fact]
    public void SelectTarget_OnlyHiddenMatches_ReturnsZero()
    {
        var target = LipSyncPlan.SelectTarget([Npc(1, "Alphinaud", 1001, visible: false)], "Alphinaud", 1001);
        Assert.Equal(IntPtr.Zero, target);
    }

    [Fact]
    public void SelectTarget_NameBeatsBaseId()
    {
        var target = LipSyncPlan.SelectTarget([Npc(1, "Other", 1001), Npc(2, "Alphinaud", 5)], "Alphinaud", 1001);
        Assert.Equal((IntPtr)2, target);
    }

    [Fact]
    public void SelectTarget_FallsBackToVisibleBaseId()
    {
        var target = LipSyncPlan.SelectTarget([Npc(1, "Other", 1001, visible: false), Npc(2, "Other", 1001)], "Alphinaud", 1001);
        Assert.Equal((IntPtr)2, target);
    }

    [Fact]
    public void SelectTarget_BaseIdZeroNeverMatches()
    {
        var target = LipSyncPlan.SelectTarget([Npc(1, "Other", 0)], "Alphinaud", 0);
        Assert.Equal(IntPtr.Zero, target);
    }

    [Fact]
    public void SelectTarget_IgnoresNonCharacters()
    {
        var target = LipSyncPlan.SelectTarget([Npc(1, "Alphinaud", character: false), Npc(2, "Alphinaud")], "Alphinaud", 0);
        Assert.Equal((IntPtr)2, target);
    }

    [Fact]
    public void SelectTarget_EmptyName_UsesBaseIdOnly()
    {
        var target = LipSyncPlan.SelectTarget([Npc(1, ""), Npc(2, "X", 7)], "", 7);
        Assert.Equal((IntPtr)2, target);
    }

    [Fact]
    public void GameLipsHold_GameTimelineOnSlot_Kicks()
        => Assert.Equal(GameLipsStep.Kick, GameLipsHold.Next(0, 634, ownLipsRunning: false, kickPending: false));

    [Fact]
    public void GameLipsHold_EmptySlot_Leaves()
        => Assert.Equal(GameLipsStep.Leave, GameLipsHold.Next(0, 0, ownLipsRunning: false, kickPending: false));

    [Fact]
    public void GameLipsHold_OwnKickPending_DropsIt()
        => Assert.Equal(GameLipsStep.DropKick, GameLipsHold.Next(GameLipsHold.SpeakNormalLong, 634, ownLipsRunning: false, kickPending: true));

    [Fact]
    public void GameLipsHold_SpeakOverrideWithoutOwnKick_Leaves()
        => Assert.Equal(GameLipsStep.Leave, GameLipsHold.Next(GameLipsHold.SpeakNormalLong, 634, ownLipsRunning: false, kickPending: false));

    [Fact]
    public void GameLipsHold_OtherOverride_Leaves()
        => Assert.Equal(GameLipsStep.Leave, GameLipsHold.Next(612, 634, ownLipsRunning: false, kickPending: true));

    // A queued line of the same speaker must not stop the lips of the line that is still playing.
    [Fact]
    public void GameLipsHold_OwnLipsRunning_LeavesTheirOverride()
        => Assert.Equal(GameLipsStep.Leave, GameLipsHold.Next(GameLipsHold.SpeakNormalLong, 634, ownLipsRunning: true, kickPending: true));
}
