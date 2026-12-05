using Echotools.Logging.Services;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Task = System.Threading.Tasks.Task;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Echokraut.Helper.Functional;
using Echokraut.DataClasses;
using System.Threading;

namespace Echokraut.Services
{
    public class LipSyncHelper : ILipSyncHelper
    {
        private readonly ILogService _log;
        private readonly IFramework _framework;
        private readonly IObjectTable _objectTable;

        public LipSyncHelper(ILogService log, IFramework framework, IObjectTable objectTable)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _framework = framework ?? throw new ArgumentNullException(nameof(framework));
            _objectTable = objectTable ?? throw new ArgumentNullException(nameof(objectTable));
        }

        // ActionTimeline exd sheet; the speak timeline loops for as long as the override is set.
        private const ushort SpeakNone = 0;
        private const ushort SpeakNormalLong = GameLipsHold.SpeakNormalLong;

        private const int PollMs = 50;
        private const uint LipsSlot = 7;
        private static readonly TimeSpan MaxGameLipsHold = TimeSpan.FromSeconds(15);
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _gameLipsHolds = [];
        // Safety net if neither Ended nor TryStopLipSync ever arrives.
        private static readonly TimeSpan MaxLipSync = TimeSpan.FromMinutes(5);

        private readonly ConcurrentDictionary<string, CancellationTokenSource> _runningTasks = [];

        private string GetTaskId(VoiceMessage message)
        {
            if (!string.IsNullOrEmpty(message.Speaker?.Name)) return message.Speaker.Name;
            if (message.SpeakerObj != null) return message.SpeakerObj.BaseId.ToString();
            return message.EventId.Id.ToString();
        }

        public async Task TryLipSync(VoiceMessage message, Func<VoiceAudibility> audibility)
        {
            TryStopLipSync(message);
            ReleaseGameLips(GetTaskId(message));

            IntPtr character =
                await _framework.RunOnFrameworkThread(() => FindSpeaker(message));
            if (character == IntPtr.Zero)
            {
                _log.Debug(nameof(TryLipSync),
                                $"No lipsync target found for speaker {message.Speaker.Name} ({message.SpeakerObj?.BaseId})",
                                message.EventId);
                return;
            }

            CancellationTokenSource cts = new(MaxLipSync);
            string taskId = GetTaskId(message);
            if (!_runningTasks.TryAdd(taskId, cts))
            {
                cts.Dispose();
                _log.Debug(nameof(TryLipSync),
                                $"Could not add CTS for {taskId}, task already running.", message.EventId);
                return;
            }

            CancellationToken token = cts.Token;
            CharacterModes initialCharacterMode = TryGetCharacterMode(character);
            bool moving = false;
            var started = DateTime.UtcNow;

            try
            {
                while (!token.IsCancellationRequested)
                {
                    var state = audibility();
                    if (state == VoiceAudibility.Ended) break;

                    bool audible = state == VoiceAudibility.Audible;
                    if (audible != moving)
                    {
                        moving = audible;
                        _log.Debug(nameof(TryLipSync),
                                   $"Lips {(moving ? "start" : "stop")} after {(DateTime.UtcNow - started).TotalMilliseconds:0}ms",
                                   message.EventId);
                        await ApplyLips(message, moving ? CharacterModes.EmoteLoop : initialCharacterMode,
                                        moving ? SpeakNormalLong : SpeakNone);
                    }

                    await Task.Delay(PollMs, token);
                }
            }
            catch (TaskCanceledException) { }
            catch (Exception ex)
            {
                _log.Error(nameof(TryLipSync), ex.ToString(), message.EventId);
            }
            finally
            {
                await ApplyLips(message, initialCharacterMode, SpeakNone);

                // Only our own entry: a newer line of the same speaker may already have registered.
                _runningTasks.TryRemove(new KeyValuePair<string, CancellationTokenSource>(taskId, cts));
                cts.Dispose();
                _log.Debug(nameof(TryLipSync), $"LipSync ended after {(DateTime.UtcNow - started).TotalMilliseconds:0}ms",
                           message.EventId);
            }
        }

        public void TryStopLipSync(VoiceMessage message)
        {
            string taskId = GetTaskId(message);
            ReleaseGameLips(taskId);
            if (_runningTasks.TryRemove(taskId, out CancellationTokenSource? cts))
            {
                try
                {
                    _log.Debug(nameof(TryStopLipSync), $"StopLipSync cancelling CTS for {taskId}",
                                    message.EventId);
                    cts.Cancel();
                }
                catch (ObjectDisposedException) { }
            }
        }

        private Task ApplyLips(VoiceMessage message, CharacterModes mode, ushort speak)
            => _framework.RunOnFrameworkThread(() =>
            {
                IntPtr c = FindSpeaker(message);
                TrySetCharacterMode(c, mode);
                TrySetLipsOverride(c, speak);
            });

        public void HoldGameLips(string speakerName, uint baseId, EKEventId eventId)
        {
            if (string.IsNullOrEmpty(speakerName)) return;
            ReleaseGameLips(speakerName);
            var cts = new CancellationTokenSource(MaxGameLipsHold);
            if (!_gameLipsHolds.TryAdd(speakerName, cts)) { cts.Dispose(); return; }

            // Called from the addon update: kick at once, every frame of delay shows on the face.
            ushort first = _framework.IsInFrameworkUpdateThread ? HoldStep(speakerName, baseId, false) : (ushort)0;

            _ = Task.Run(async () =>
            {
                bool kickPending = first != 0;
                try
                {
                    ushort kicked = first;
                    while (!cts.Token.IsCancellationRequested)
                    {
                        if (kicked != 0)
                        {
                            _log.Debug(nameof(HoldGameLips), $"Stopped the game's own lip timeline {kicked} on {speakerName}", eventId);
                            await _framework.DelayTicks(1, cts.Token);
                        }
                        else
                        {
                            await Task.Delay(PollMs, cts.Token);
                        }
                        bool pending = kickPending;
                        kicked = await _framework.RunOnFrameworkThread(() => cts.Token.IsCancellationRequested ? (ushort)0 : HoldStep(speakerName, baseId, pending));
                        kickPending = kicked != 0;
                    }
                }
                catch (TaskCanceledException) { }
                catch (Exception ex)
                {
                    _log.Error(nameof(HoldGameLips), ex.ToString(), eventId);
                }
                finally
                {
                    // Released between kick and drop: our one-frame override would otherwise stay on the face.
                    if (kickPending)
                        await DropPendingKick(speakerName, baseId, eventId);
                    _gameLipsHolds.TryRemove(new KeyValuePair<string, CancellationTokenSource>(speakerName, cts));
                    cts.Dispose();
                }
            });
        }

        private async Task DropPendingKick(string speakerName, uint baseId, EKEventId eventId)
        {
            try
            {
                await _framework.RunOnFrameworkThread(() => HoldStep(speakerName, baseId, true, kickAllowed: false));
            }
            catch (Exception ex)
            {
                _log.Error(nameof(HoldGameLips), ex.ToString(), eventId);
            }
        }

        public Task<bool> HoldGameLipsWhile(string speakerName, uint baseId, EKEventId eventId, Func<Task<bool>> process)
        {
            HoldGameLips(speakerName, baseId, eventId);
            Task<bool> voiced;
            try { voiced = process(); }
            catch
            {
                ReleaseGameLips(speakerName);
                throw;
            }
            _ = voiced.ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully || !t.Result)
                    ReleaseGameLips(speakerName);
            }, TaskScheduler.Default);
            return voiced;
        }

        public void ReleaseGameLips(string speakerName)
        {
            if (!_gameLipsHolds.TryRemove(speakerName, out var cts)) return;
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        // Clearing the slot id alone leaves the running animation on the face (measured 2026-12-02).
        // Returns the game timeline it replaced by a kick, 0 otherwise.
        private unsafe ushort HoldStep(string speakerName, uint baseId, bool kickPending, bool kickAllowed = true)
        {
            Character* character = (Character*)TryFindCharacter(speakerName, baseId);
            if (character == null) return 0;
            ushort current = character->Timeline.TimelineSequencer.GetSlotTimeline(LipsSlot);
            switch (GameLipsHold.Next(character->Timeline.LipsOverride, current, _runningTasks.ContainsKey(speakerName), kickPending))
            {
                case GameLipsStep.DropKick:
                    character->Timeline.SetLipsOverrideTimeline(SpeakNone);
                    return 0;
                case GameLipsStep.Kick when kickAllowed:
                    character->Timeline.SetLipsOverrideTimeline(SpeakNormalLong);
                    return current;
                default:
                    return 0;
            }
        }

        private IntPtr FindSpeaker(VoiceMessage message)
            => TryFindCharacter(message.Speaker.Name, message.SpeakerObj?.BaseId ?? 0);

        private unsafe void TrySetLipsOverride(IntPtr _character, ushort lipsOverride)
        {
            Character* character = (Character*)_character;
            if (character == null) return;
            character->Timeline.SetLipsOverrideTimeline(lipsOverride);
        }

        private unsafe CharacterModes TryGetCharacterMode(IntPtr _character)
        {
            Character* character = (Character*)_character;
            if (character == null) return CharacterModes.None;
            return character->Mode;
        }

        private unsafe void TrySetCharacterMode(IntPtr _character, CharacterModes mode)
        {
            Character* character = (Character*)_character;
            if (character == null) return;
            character->SetMode(mode, 0);
        }

        public IntPtr TryFindCharacter(string name, uint? baseId)
            => LipSyncPlan.SelectTarget(Candidates(), name, baseId ?? 0);

        private IEnumerable<LipSyncCandidate> Candidates()
        {
            foreach (IGameObject gameObject in _objectTable)
            {
                bool isCharacter = gameObject is ICharacter;
                yield return new LipSyncCandidate(gameObject.Address, gameObject.Name.TextValue, gameObject.BaseId,
                                                  isCharacter, isCharacter && IsVisible(gameObject.Address));
            }
        }

        private static unsafe bool IsVisible(IntPtr address)
        {
            var obj = (GameObject*)address;
            return obj != null && obj->RenderFlags == VisibilityFlags.None;
        }
    }
}
