using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Services.Queue;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Moq;
using Xunit;

namespace Echokraut.Tests;

public class DialogMuteControlTests
{
    private const uint BaseId = 1012345;

    private static VoiceMessage Line(uint npcBaseId = BaseId) => new()
    {
        Text = "Hello.",
        OriginalText = "Hello.",
        Speaker = new NpcMapData(ObjectKind.EventNpc) { Name = "Alisaie" },
        SpeakerObj = new Mock<IGameObject>().Object,
        NpcBaseId = npcBaseId,
        Source = TextSource.AddonTalk,
        EventId = new EKEventId(1, TextSource.AddonTalk),
    };

    [Fact]
    public void LineStoppedByMute_StaysMutable_AfterTheQueueReleasedTheGameObject()
    {
        var muted = new HashSet<uint>();
        var queue = new VoiceMessageQueue();
        var message = Line();
        queue.Enqueue(message);
        queue.TryDequeuePendingGeneration(out var entry);

        muted.Add(DialogMuteControl.SpeakerKey(message));
        queue.MarkAsCancelled(entry!.Id);

        Assert.Null(message.SpeakerObj);
        Assert.True(DialogMuteControl.IsEnabled(message, inDialog: true, isVoiced: false));
        Assert.True(DialogMuteControl.IsChecked(message, muted.Contains));

        muted.Remove(DialogMuteControl.SpeakerKey(message));
        Assert.False(DialogMuteControl.IsChecked(message, muted.Contains));
    }

    [Fact]
    public void SpeakerKey_IsTheNpcBaseId_AndZeroWithoutAMessage()
    {
        Assert.Equal(BaseId, DialogMuteControl.SpeakerKey(Line()));
        Assert.Equal(0u, DialogMuteControl.SpeakerKey(null));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void IsEnabled_NeedsDialogueAndAnUnvoicedLine(bool inDialog, bool isVoiced, bool expected)
        => Assert.Equal(expected, DialogMuteControl.IsEnabled(Line(), inDialog, isVoiced));

    [Fact]
    public void WithoutASpeaker_TheBoxIsDisabledAndNeverAsksTheMuteList()
    {
        var asked = false;
        bool IsMuted(uint _) { asked = true; return true; }

        Assert.False(DialogMuteControl.IsEnabled(Line(npcBaseId: 0), inDialog: true, isVoiced: false));
        Assert.False(DialogMuteControl.IsEnabled(null, inDialog: true, isVoiced: false));
        Assert.False(DialogMuteControl.IsChecked(Line(npcBaseId: 0), IsMuted));
        Assert.False(DialogMuteControl.IsChecked(null, IsMuted));
        Assert.False(asked);
    }
}
