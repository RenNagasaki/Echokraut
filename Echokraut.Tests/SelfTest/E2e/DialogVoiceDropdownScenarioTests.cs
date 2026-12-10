using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Echokraut.Services;
using Echokraut.Services.SelfTest;
using Echokraut.Services.SelfTest.Checks;
using Echokraut.Services.SelfTest.E2e;
using Echokraut.Services.SelfTest.E2e.Scenarios;
using Echokraut.Services.SelfTest.E2e.Stages;
using Echotools.Logging.Enums;
using Moq;
using Xunit;
using static Echokraut.Tests.SelfTest.SelfTestFixtures;

namespace Echokraut.Tests.SelfTest.E2e;

/// <summary>Scenario <c>dialog-voice-dropdown</c> against a voices folder on disk and a voice list rebuilt from it on reload.</summary>
public sealed class DialogVoiceDropdownScenarioTests : IDisposable
{
    private const string Original = "Male_Hyur_NPC001.wav";
    private const string Copy = "Male_Hyur_EkE2EDropdownr1.wav";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ek-dropdown-" + Guid.NewGuid().ToString("N"));
    private readonly Configuration _config = LiveConfig();
    private readonly Mock<IBackendService> _backend = new();
    private readonly Mock<INpcDataService> _npcData = new();
    private readonly Mock<IAudioPlaybackService> _playback = new();
    private readonly Mock<IVoiceMessageProcessor> _processor = new();
    private readonly Mock<IFramework> _framework = new();
    private readonly Mock<IClientState> _clientState = new();
    private readonly Mock<IDatabaseService> _db = new();
    private readonly E2eState _state;
    private readonly NpcMapData _npc = new(ObjectKind.EventNpc)
    {
        Name = PipelineCheck.SpeakerName, Gender = Genders.Male, Race = NpcRaces.Hyur, RaceStr = "Hyur", voice = Original,
    };
    private readonly List<string> _savedVoices = [];
    private readonly List<string> _idsAtFirstReload = [];
    private List<EchokrautVoice> _voices = [];
    private int _revision = 7;
    private bool _reloadSeesFiles = true;
    private bool _reloadRerollsTheSpeaker;

    public DialogVoiceDropdownScenarioTests()
    {
        _config.EchokrauTts.InstanceType = AlltalkInstanceType.Local;
        var baseState = E2eStateStoreTests.State();
        baseState.Request = baseState.Request with { InstallRoot = _root };
        _state = baseState;
        Directory.CreateDirectory(Samples);
        foreach (var file in new[] { "Narrator.wav", Original, "Male_Hyur_NPC002.wav", "Male_Hyur_Alphinaud.wav", "Female_Elezen_Alisaie.wav" })
            File.WriteAllBytes(Path.Combine(Samples, file), [1, 2, 3]);
        Rescan();

        _clientState.SetupGet(c => c.ClientLanguage).Returns(ClientLanguage.English);
        _framework.Setup(f => f.RunOnFrameworkThread(It.IsAny<Func<Task<SelfTestSpeech>>>()))
            .Returns((Func<Task<SelfTestSpeech>> func) => func());
        _processor.Setup(p => p.ProcessSelfTestSpeechAsync(It.IsAny<EKEventId>(), PipelineCheck.SpeakerName, It.IsAny<string>()))
            .Returns((EKEventId e, string _, string t) =>
                Task.FromResult(new SelfTestSpeech(new VoiceMessage { Source = e.TextSource, Text = t, Speaker = _npc }, _npc)));
        _npcData.Setup(n => n.GetEchokrautVoices()).Returns(() => _voices);
        _npcData.SetupGet(n => n.VoicesRevision).Returns(() => _revision);
        _npcData.Setup(n => n.SaveCharacter(It.IsAny<NpcMapData>())).Callback((NpcMapData n) => _savedVoices.Add(n.voice));
        _backend.Setup(b => b.IsVoiceFittingForNpc(It.IsAny<EchokrautVoice?>(), It.IsAny<NpcMapData>()))
            .Returns((EchokrautVoice? v, NpcMapData n) => v != null && v.AllowedGenders.Contains(n.Gender) && v.AllowedRaces.Contains(n.Race));
        _backend.Setup(b => b.SetBackendType(It.IsAny<TTSBackends>())).Callback(() =>
        {
            if (_idsAtFirstReload.Count == 0) _idsAtFirstReload.AddRange(_state.CreatedIds);
            if (_reloadSeesFiles) Rescan();
            else _revision++;
            if (_reloadRerollsTheSpeaker) _npc.voice = "Male_Hyur_NPC002.wav";
        });
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Samples => TtsPaths.EchokrauTtsSamples(_root);

    /// <summary>Like MapVoices + RefreshSelectables: one voice per WAV, tokens from the file name, revision bumped.</summary>
    private void Rescan()
    {
        _voices = Directory.GetFiles(Samples, "*.wav").Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => VoiceOf(f!)).ToList();
        _npc.Voices = _voices.FindAll(v => v.IsSelectable(_npc.Name, _npc.Gender, _npc.Race, _npc.BodyType));
        _revision++;
    }

    private static EchokrautVoice VoiceOf(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var parts = name.Split('_');
        var voice = new EchokrautVoice
        {
            BackendVoice = file, VoiceName = name, IsDefault = file == "Narrator.wav", UseAsRandom = name.Contains("NPC"),
        };
        if (parts.Length > 0 && Enum.TryParse<Genders>(parts[0], true, out var gender)) voice.AllowedGenders.Add(gender);
        if (parts.Length > 1 && Enum.TryParse<NpcRaces>(parts[1].Split('-')[0], true, out var race)) voice.AllowedRaces.Add(race);
        return voice;
    }

    private DialogVoiceDropdownScenario Scenario() => new(_config, _backend.Object, _npcData.Object, _playback.Object,
        new E2eSelfTestSpeaker(_processor.Object, _framework.Object, _clientState.Object, _db.Object, _npcData.Object, Log().Object));

    private Task<SelfTestResult> RunAsync() =>
        Scenario().RunAsync(new E2eContext(_state, () => { }, _ => { }), new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);

    [Fact]
    public async Task AddRemoveAndVcmChange_Passes_AndLeavesNothingBehind()
    {
        var r = await RunAsync();

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal(
            "add: 'Male_Hyur_EkE2EDropdownr1.wav' offered (revision 8 -> 9); remove: gone (revision 9 -> 10), selection 'NPC001' kept; " +
            "VCM: 'Male_Hyur_NPC001.wav' -> 'Male_Hyur_Alphinaud.wav' selected as 'Alphinaud'.", r.Detail);
        Assert.False(File.Exists(Path.Combine(Samples, Copy)));
        Assert.Empty(_state.CreatedIds);
        Assert.Equal(["Male_Hyur_Alphinaud.wav", Original], _savedVoices);
        Assert.Equal(Original, _npc.voice);
        _npcData.Verify(n => n.RemoveCharacter(_npc), Times.Once);
    }

    [Fact]
    public async Task SpeakerAndCopy_AreListedBeforeTheyExist()
    {
        await RunAsync();

        Assert.Equal([CleanupStage.CharacterPrefix + PipelineCheck.SpeakerName, CleanupStage.WavPrefix + Path.Combine(Samples, Copy)],
            _idsAtFirstReload);
    }

    [Fact]
    public async Task ReloadMissesTheNewFile_FailsAtAdd_AndRemovesTheCopy()
    {
        _reloadSeesFiles = false;

        var r = await RunAsync();

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("add: 'Male_Hyur_EkE2EDropdownr1.wav' not offered after the reload (revision 8 -> 9).", r.Detail);
        Assert.False(File.Exists(Path.Combine(Samples, Copy)));
        Assert.Empty(_state.CreatedIds);
    }

    [Fact]
    public async Task ReloadChangesTheAssignedVoice_FailsAtRemove()
    {
        _reloadRerollsTheSpeaker = true;

        var r = await RunAsync();

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("remove: the speaker's voice changed to 'Male_Hyur_NPC002.wav' (was 'Male_Hyur_NPC001.wav').", r.Detail);
        Assert.Equal(Original, _npc.voice);
    }

    [Fact]
    public async Task NoVoiceFitsTheSpeaker_IsSkipped_AndCreatesNothing()
    {
        foreach (var file in new[] { Original, "Male_Hyur_NPC002.wav", "Male_Hyur_Alphinaud.wav" })
            File.Delete(Path.Combine(Samples, file));
        Rescan();

        var r = await RunAsync();

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Equal("No voice fits 'Male - Hyur - Echokraut Selftest' to copy.", r.Detail);
        Assert.Equal(2, Directory.GetFiles(Samples).Length);
        Assert.Empty(_state.CreatedIds);
    }

    [Fact]
    public async Task OnlyNpcPackVoices_TheCopyCarriesNoNpcToken_AndPasses()
    {
        File.Delete(Path.Combine(Samples, "Male_Hyur_Alphinaud.wav"));
        Rescan();

        var r = await RunAsync();

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.StartsWith("add: 'Male_Hyur_EkE2EDropdownr1.wav' offered", r.Detail);
        Assert.Contains("VCM: 'Male_Hyur_NPC001.wav' -> 'Male_Hyur_NPC002.wav'", r.Detail);
    }

    [Fact]
    public async Task SpeakerWithoutGenderAndRace_GetsAFittingProfileFirst()
    {
        _npc.Gender = Genders.None;
        _npc.Race = NpcRaces.Unknown;
        _npc.voice = "Female_Elezen_Alisaie.wav";
        Rescan();

        var r = await RunAsync();

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal((Genders.Male, NpcRaces.Hyur), (_npc.Gender, _npc.Race));
        Assert.StartsWith("profile: Male Hyur, voice 'Male_Hyur_NPC001.wav'; add: 'Male_Hyur_EkE2EDropdownr1.wav' offered", r.Detail);
    }

    [Fact]
    public async Task RemoteEngine_IsSkipped()
    {
        _config.EchokrauTts.InstanceType = AlltalkInstanceType.Remote;

        var r = await RunAsync();

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Equal("The voices folder is only local with a local engine.", r.Detail);
        _processor.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Male_Hyur_Alphinaud.wav", "r1", "Male_Hyur_EkE2EDropdownr1.wav")]
    [InlineData("Female_Elezen-Elder_Some_Name.wav", "20261207-101500", "Female_Elezen-Elder_EkE2EDropdown20261207101500.wav")]
    public void CopyName_KeepsGenderAndRaceTokens(string source, string runId, string expected) =>
        Assert.Equal(expected, DialogVoiceDropdownScenario.CopyName(source, runId));
}
