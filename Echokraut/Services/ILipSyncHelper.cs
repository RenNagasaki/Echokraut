using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using System;
using System.Threading.Tasks;

namespace Echokraut.Services;

public interface ILipSyncHelper
{
    // Moves the speaker's lips whenever audibility reports Audible; returns once it reports Ended
    // or TryStopLipSync is called.
    Task TryLipSync(VoiceMessage message, Func<VoiceAudibility> audibility);
    void TryStopLipSync(VoiceMessage message);
    // Keeps the game's own speak animation off the speaker's mouth until our lips start,
    // the line is stopped, or a timeout passes.
    void HoldGameLips(string speakerName, uint baseId, EKEventId eventId);
    // HoldGameLips, then runs process; a line it reports as not voiced gets the game's lips back.
    Task<bool> HoldGameLipsWhile(string speakerName, uint baseId, EKEventId eventId, Func<Task<bool>> process);
    // Gives the mouth back to the game, e.g. when the line will not be voiced after all.
    void ReleaseGameLips(string speakerName);
}
