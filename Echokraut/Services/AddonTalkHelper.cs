using System;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Echokraut.DataClasses;
using Echotools.Logging.DataClasses;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;
using Echokraut.Enums;
using Echotools.Logging.Enums;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Objects.Types;
using Echokraut.Helper.Functional;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Echokraut.Services;
using Echotools.Logging.Services;

namespace Echokraut.Services;

public unsafe class AddonTalkHelper : IAddonTalkHelper
{
    private record struct AddonTalkState(string? Speaker, string? Text);

    // Injected dependencies
    private readonly IVoiceMessageProcessor _voiceProcessor;
    private readonly IAddonLifecycle _addonLifecycle;
    private readonly IAudioPlaybackService _audioPlayback;
    private readonly ICondition _condition;
    private readonly ILogService _log;
    private readonly Configuration _configuration;
    private readonly IAddonCancelService _cancelService;
    private readonly IGameObjectService _gameObjects;
    private readonly ITextProcessingService _textProcessing;
    private readonly ISoundHelper _soundHelper;
    private readonly ILipSyncHelper _lipSync;
    private readonly IFramework _framework;

    /// <summary>
    /// Wait before advancing a box that has nothing left to speak: the box has only just appeared,
    /// and a click while it is still being written out only completes the text.
    /// </summary>
    internal static readonly TimeSpan AlreadySpokenAdvanceDelay = TimeSpan.FromMilliseconds(800);

    public static Vector2 AddonPos { get; private set; }
    public static float AddonWidth { get; private set; }
    public static float AddonHeight { get; private set; }
    public static float AddonScale { get; private set; } = 1f;

    private bool wasTalking = false;
    private bool wasWatchingCutscene = false;
    private readonly VoiceLineSkipGuard _voiceSkip = new();

    private readonly IDialogStateService _dialogState;
    public void NotifyNextIsVoice() => _voiceSkip.Notify();

    public static nint Address { get; set; }
    private static AddonTalkState lastValue;

    public AddonTalkHelper(
        IVoiceMessageProcessor voiceProcessor,
        IAddonLifecycle addonLifecycle,
        IAudioPlaybackService audioPlayback,
        ICondition condition,
        ILogService log,
        Configuration configuration,
        IAddonCancelService cancelService,
        IGameObjectService gameObjects,
        ITextProcessingService textProcessing,
        ISoundHelper soundHelper,
        IDialogStateService dialogState,
        IFramework framework,
        ILipSyncHelper lipSync)
    {
        _lipSync = lipSync ?? throw new ArgumentNullException(nameof(lipSync));
        _voiceProcessor = voiceProcessor ?? throw new ArgumentNullException(nameof(voiceProcessor));
        _addonLifecycle = addonLifecycle ?? throw new ArgumentNullException(nameof(addonLifecycle));
        _audioPlayback = audioPlayback ?? throw new ArgumentNullException(nameof(audioPlayback));
        _condition = condition ?? throw new ArgumentNullException(nameof(condition));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _cancelService = cancelService ?? throw new ArgumentNullException(nameof(cancelService));
        _gameObjects = gameObjects ?? throw new ArgumentNullException(nameof(gameObjects));
        _textProcessing = textProcessing ?? throw new ArgumentNullException(nameof(textProcessing));
        _soundHelper = soundHelper ?? throw new ArgumentNullException(nameof(soundHelper));
        _soundHelper.TalkVoiceLine += NotifyNextIsVoice;

        HookIntoFrameworkUpdate();
        _dialogState = dialogState ?? throw new ArgumentNullException(nameof(dialogState));
        _framework = framework ?? throw new ArgumentNullException(nameof(framework));

    }

    public void RecreateInference()
    {
        _audioPlayback.RecreationStarted = true;
        lastValue = new AddonTalkState(null, null);
    }

    private void HookIntoFrameworkUpdate()
    {
        _addonLifecycle.RegisterListener(AddonEvent.PreReceiveEvent, "Talk", OnPreReceiveEvent);
        _addonLifecycle.RegisterListener(AddonEvent.PostDraw, "Talk", OnPostDraw);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "Talk", OnPostUpdate);
        // Second close signal. OnPostUpdate only sees the close while the addon still receives
        // updates — when Talk is torn down outright (cutscene end, zoning, ESC) that never
        // happens, InDialog stays true and queued lines keep playing after the box is gone.
        _addonLifecycle.RegisterListener(AddonEvent.PreFinalize, "Talk", OnPreFinalize);
    }
    
    private void OnPreReceiveEvent(AddonEvent type, AddonArgs args)
    {
        if (args is not AddonReceiveEventArgs eventArgs)
            return;

        var eventData = (AtkEventData*)eventArgs.AtkEventData;
        if (eventData == null)
            return;

        var eventType = (AtkEventType)eventArgs.AtkEventType;
        var isControllerButtonClick = eventType == AtkEventType.InputReceived && eventData->InputData.InputId == 1;
        var isDialogueAdvancing = 
            (eventType == AtkEventType.MouseClick && ((byte)eventData->MouseData.Modifier & 0b0001_0000) == 0) || 
            (AtkEventType)eventArgs.AtkEventType == AtkEventType.InputReceived;

        // Check if click is inside an owned Echokraut window — don't cancel speech
        if (eventType == AtkEventType.MouseClick && _dialogState.IsInsideOwnedWindow != null
            && _dialogState.IsInsideOwnedWindow(new System.Numerics.Vector2(eventData->MouseData.PosX, eventData->MouseData.PosY)))
            return;

        if (isControllerButtonClick || isDialogueAdvancing)
            if (_configuration.CancelSpeechOnTextAdvance)
                _cancelService.Cancel(_dialogState.CurrentVoiceMessage);
    }

    private unsafe void OnPostUpdate(AddonEvent type, AddonArgs args)
    {
        var addonTalk = (AddonTalk*)args.Addon.Address.ToPointer();

        if (addonTalk != null)
        {
            var visible = addonTalk->AtkUnitBase.IsVisible;
            if (!visible && wasTalking)
                HandleAddonClosed(nameof(OnPostUpdate));
        }
    }

    private void OnPreFinalize(AddonEvent type, AddonArgs args)
    {
        if (wasTalking)
            HandleAddonClosed(nameof(OnPreFinalize));
    }

    /// <summary>
    /// Single close path for the Talk addon: stop treating us as "in dialog", flush the queued
    /// AddonTalk lines and forget the current speaker. Idempotent — <see cref="wasTalking"/>
    /// guards against the two close signals (PostUpdate / PreFinalize) both firing.
    /// </summary>
    private void HandleAddonClosed(string source)
    {
        _log.Info(source, "Addon closed", new EKEventId(0, TextSource.AddonTalk));
        wasTalking = false;
        _audioPlayback.InDialog = false;
        lastValue = new AddonTalkState();
        if (_configuration.CancelSpeechOnTextAdvance)
            _cancelService.Cancel(_dialogState.CurrentVoiceMessage, true);
        _dialogState.CurrentVoiceMessage = null;
        // Reset alias-resolution tracking — the next dialog may spawn a different
        // cast of NPCs and the "already spoken" disambiguation must start fresh.
        _dialogState.ClearResolvedSpeakers();
    }

    private unsafe void OnPostDraw(AddonEvent type, AddonArgs args)
    {
        var addonTalk = (AddonTalk*)args.Addon.Address.ToPointer();
        Address = args.Addon;
        if (addonTalk != null)
        {
            AddonPos = new Vector2(addonTalk->GetX(), addonTalk->GetY());
            AddonWidth = addonTalk->GetScaledWidth(true);
            AddonHeight = addonTalk->GetScaledHeight(true);
            AddonScale = addonTalk->Scale;
            Handle(addonTalk);
        }
    }

    private unsafe void Handle(AddonTalk* addonTalk)
    {
        if (!_configuration.Enabled) return;
        if (!_configuration.VoiceDialogue) return;
        if (addonTalk == null || !addonTalk->AtkUnitBase.IsVisible) return;
        var state = GetTalkAddonState(addonTalk);
        Mutate(state);
    }

    private void Mutate(AddonTalkState nextValue)
    {
        if (lastValue.Equals(nextValue))
            return;

        lastValue = nextValue;
        HandleChange(nextValue);
    }

    private unsafe AddonTalkState GetTalkAddonState(AddonTalk* addonTalk)
    {
        var addonTalkText = ReadText();
        return addonTalkText != null
            ? new AddonTalkState(addonTalkText.Speaker, addonTalkText.Text)
            : default;
    }

    private void HandleChange(AddonTalkState state)
    {
        _audioPlayback.RecreationStarted = true;
        var (speaker, text) = state;
        var voiceNext = _voiceSkip.ConsumeIsVoice(500);
        _dialogState.IsVoiced = false;

        var _baseId = _log.Start(nameof(HandleChange), TextSource.AddonTalk);
        var eventId = new EKEventId(_baseId.Id, _baseId.TextSource);

        // Notify observers that the addon state was advanced
        if (_configuration.CancelSpeechOnTextAdvance)
            _cancelService.Cancel(_dialogState.CurrentVoiceMessage);

        text = _textProcessing.NormalizePunctuation(text);

        _log.Info(nameof(HandleChange), $"\"{text}\"", eventId);

        //ObjectTableUtils.TryGetUnnamedObject(clientState, objects, speaker, eventId);
        if (voiceNext)
        {
            _log.Info(nameof(HandleChange), $"Skipping voice-acted line: {text}", eventId);
            _log.End(nameof(HandleChange), eventId);
            _audioPlayback.RecreationStarted = false;
            _dialogState.IsVoiced = true;
            return;
        }

        if (_condition[ConditionFlag.OccupiedSummoningBell] && !_configuration.VoiceRetainers)
        {
            _log.Info(nameof(HandleChange), $"Skipping retainer line: {text}", eventId);
            _log.End(nameof(HandleChange), eventId);
            _audioPlayback.RecreationStarted = false;
            return;
        }

        if (_condition[ConditionFlag.WatchingCutscene] || _condition[ConditionFlag.OccupiedInCutSceneEvent] || _condition[ConditionFlag.OccupiedInQuestEvent])
        {
            wasWatchingCutscene = true;
            _gameObjects.TryGetNextUnknownCharacter(eventId);
            if (speaker == "???")
                speaker = _gameObjects.NextUnknownCharacter?.Name.TextValue ?? "???";
            _log.Debug(nameof(HandleChange), $"Got ??? speaker: \"{speaker}\"", eventId);
        }
        else if (wasWatchingCutscene)
        {
            _gameObjects.ClearLastUnknownState();
            wasWatchingCutscene = false;
        }

        // Find the game object this speaker is representing
        var speakerObj = speaker != null ? _gameObjects.GetGameObjectByName(speaker, eventId) : null;
        var lipsSpeaker = speakerObj?.Name.TextValue ?? speaker ?? "";
        _audioPlayback.InDialog = true;

        wasTalking = true;
        _ = _lipSync.HoldGameLipsWhile(lipsSpeaker, speakerObj?.BaseId ?? 0, eventId, () => speakerObj != null
            ? _voiceProcessor.ProcessSpeechAsync(eventId, speakerObj, speakerObj.Name, text)
            : _voiceProcessor.ProcessSpeechAsync(eventId, null, state.Speaker ?? "", text));
    }

    public unsafe AddonTalkText? ReadText()
    {
        var addonTalk = GetAddonTalk();
        return addonTalk == null ? null : TalkTextHelper.ReadTalkAddon(addonTalk);
    }

    public unsafe bool IsVisible()
    {
        var addonTalk = GetAddonTalk();
        return addonTalk != null && addonTalk->AtkUnitBase.IsVisible;
    }

    private unsafe AddonTalk* GetAddonTalk()
    {
        return (AddonTalk*)Address.ToPointer();
    }

    public void Click(EKEventId eventId)
    {
        ClickHelper.ClickDialogue(_log, Address, eventId);
    }

    public void AdvanceAlreadySpoken(EKEventId eventId)
    {
        if (!_configuration.AutoAdvanceTextAfterSpeechCompleted) return;

        var box = lastValue;
        _ = Task.Delay(AlreadySpokenAdvanceDelay).ContinueWith(_ => _framework.RunOnFrameworkThread(() =>
        {
            // The player may have advanced or closed it in the meantime: never click the next box.
            if (!wasTalking || !lastValue.Equals(box))
            {
                _log.Debug(nameof(AdvanceAlreadySpoken), "Box changed, not advancing", eventId);
                return;
            }
            Click(eventId);
        }), TaskScheduler.Default);
    }

    public void Dispose()
    {
        _soundHelper.TalkVoiceLine -= NotifyNextIsVoice;
        _addonLifecycle.UnregisterListener(AddonEvent.PreReceiveEvent, "Talk", OnPreReceiveEvent);
        _addonLifecycle.UnregisterListener(AddonEvent.PostDraw, "Talk", OnPostDraw);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "Talk", OnPostUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PreFinalize, "Talk", OnPreFinalize);
    }
}
