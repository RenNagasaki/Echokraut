using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Echokraut.Services;
using Echokraut.Services.SelfTest;
using Echokraut.Services.SelfTest.E2e;
using Echokraut.Services.SelfTest.E2e.Scenarios;
using Echotools.Logging.DataClasses;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

public sealed class AllTalkSwitchScenarioTests : IDisposable
{
    private const int Port = 7851;
    private readonly string _root = Path.Join(Path.GetTempPath(), "ekswitch-" + Guid.NewGuid().ToString("N"));
    private readonly Configuration _config;
    private readonly E2eState _state = E2eStateStoreTests.State();
    private readonly Mock<ITtsVoiceSyncService> _voiceSync = new();
    private readonly Mock<IAlltalkInstanceService> _allTalk = new();
    private readonly Mock<IEchokrauTtsInstanceService> _engine = new();
    private readonly Mock<IBackendService> _backend = new();
    private readonly Mock<INpcDataService> _npcData = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));

    private bool _ekRunning = true;
    private string _ekFailure = "";
    private bool _ekStartWorks = true;
    private bool _allTalkRunning;
    private bool _allTalkPort;
    private E2eAllTalkProcesses _processes = new(0, 0);
    private bool _allTalkStarts = true;
    private bool _stopKillsProcess = true;
    private bool _stopClosesPort = true;
    private bool _stopEndsRunning = true;
    private Action<TTSBackends>? _onSwitch;
    private Action? _onAllTalkStart;
    private string? _processQueryFolder;

    public AllTalkSwitchScenarioTests()
    {
        Directory.CreateDirectory(Path.Join(_root, "echokrautts", ".venv", "Scripts"));
        File.WriteAllText(Path.Join(_root, "echokrautts", ".venv", "Scripts", "python.exe"), "");
        _config = new Configuration { TtsInstallRoot = _root, BackendSelection = TTSBackends.EchokrauTTS };
        _config.EchokrauTts.InstanceType = AlltalkInstanceType.Local;
        _config.Alltalk.BaseUrl = $"http://127.0.0.1:{Port}";
        _config.Alltalk.InstanceType = AlltalkInstanceType.None;
        _config.Alltalk.LocalInstall = false;

        _engine.SetupGet(e => e.InstanceRunning).Returns(() => _ekRunning);
        _engine.SetupGet(e => e.LaunchFailure).Returns(() => _ekFailure);
        _engine.SetupGet(e => e.CurrentInstallStatus).Returns("");
        _engine.Setup(e => e.StopInstance(It.IsAny<EKEventId>())).Callback(() => _ekRunning = false);
        _engine.Setup(e => e.StartInstance()).Callback(() =>
        {
            // The real installer start sends shutdown to every other installer: AllTalk dies with it.
            _allTalkRunning = false;
            _allTalkPort = false;
            _processes = new E2eAllTalkProcesses(0, 0);
            if (_ekStartWorks) _ekRunning = true;
            else _ekFailure = "wrapper crashed";
        });
        _backend.Setup(b => b.IsBackendReachableAsync()).ReturnsAsync(true);

        _allTalk.SetupGet(a => a.InstanceRunning).Returns(() => _allTalkRunning);
        _allTalk.Setup(a => a.StartInstance()).Callback(() =>
        {
            _onAllTalkStart?.Invoke();
            if (!_allTalkStarts) return;
            _allTalkRunning = true;
            _allTalkPort = true;
            _processes = new E2eAllTalkProcesses(2, 1);
        });
        _allTalk.Setup(a => a.StopInstance(It.IsAny<EKEventId>())).Callback(() =>
        {
            if (_stopEndsRunning) _allTalkRunning = false;
            if (_stopClosesPort) _allTalkPort = false;
            if (_stopKillsProcess) _processes = new E2eAllTalkProcesses(0, 0);
        });

        _voiceSync.Setup(v => v.SwitchEngine(It.IsAny<TTSBackends>())).Callback((TTSBackends to) =>
        {
            _onSwitch?.Invoke(to);
            var old = _config.BackendSelection;
            if (old == to) return;
            if (old == TTSBackends.EchokrauTTS) _engine.Object.StopInstance(new EKEventId(0, default));
            else _allTalk.Object.StopInstance(new EKEventId(0, default));
            _config.BackendSelection = to;
        });
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private string StubFolder => Path.Join(_root, TtsPaths.AllTalkFolder);

    private AllTalkSwitchScenario Scenario() => new(_config, _voiceSync.Object, _allTalk.Object, _engine.Object,
        new E2eEngineWait(_engine.Object, _backend.Object, _npcData.Object, TimeSpan.FromMilliseconds(1)),
        (port, _) => Task.FromResult(port == Port && _allTalkPort),
        folder => { _processQueryFolder = folder; return _processes; },
        _time, (d, _) => { _time.Advance(d); return Task.CompletedTask; });

    private E2eContext Ctx() => new(_state, () => { }, _ => { });

    private static CancellationToken Soon() => new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token;

    private void AssertEverythingPutBack()
    {
        Assert.False(Directory.Exists(StubFolder));
        Assert.False(File.Exists(E2eAllTalkStub.ReadyFile(_root)));
        Assert.Equal(TTSBackends.EchokrauTTS, _config.BackendSelection);
        Assert.Equal(AlltalkInstanceType.None, _config.Alltalk.InstanceType);
        Assert.False(_config.Alltalk.LocalInstall);
        Assert.DoesNotContain(E2eAllTalkStub.CreatedId, _state.CreatedIds);
        Assert.Empty(_state.TouchedOptions);
        Assert.False(_state.Marks.ContainsKey(AllTalkSwitchScenario.OriginalMark));
        Assert.True(_ekRunning);
        Assert.False(_allTalkRunning);
    }

    [Fact]
    public async Task Switch_StopsAllTalk_EkComesBack_Passes_AndPutsEverythingBack()
    {
        var r = await Scenario().RunAsync(Ctx(), Soon());

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal("AllTalk stub ready on port 7851; switch to EchokrauTTS stopped it: not running, port closed, "
            + "no stub or 'start' installer process; EchokrauTTS ready again. SwitchEngine copies the voice samples both ways.",
            r.Detail);
        Assert.Equal(StubFolder, _processQueryFolder);
        AssertEverythingPutBack();
        _voiceSync.Verify(v => v.SwitchEngine(TTSBackends.Alltalk), Times.Once);
        _voiceSync.Verify(v => v.SwitchEngine(TTSBackends.EchokrauTTS), Times.Once);
    }

    [Fact]
    public async Task CreatedIdAndOriginals_AreRecorded_BeforeTheFirstSwitch()
    {
        List<string>? ids = null;
        Dictionary<string, string>? touched = null;
        string? mark = null;
        _onSwitch = to =>
        {
            if (to != TTSBackends.Alltalk) return;
            ids = new List<string>(_state.CreatedIds);
            touched = new Dictionary<string, string>(_state.TouchedOptions);
            _state.Marks.TryGetValue(AllTalkSwitchScenario.OriginalMark, out mark);
        };

        await Scenario().RunAsync(Ctx(), Soon());

        Assert.Equal([E2eAllTalkStub.CreatedId], ids);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(TTSBackends.EchokrauTTS), touched![nameof(Configuration.BackendSelection)]);
        Assert.Equal("{\"InstanceType\":\"None\",\"LocalInstall\":false}", mark);
    }

    [Fact]
    public async Task StaleReadyTxt_IsDeleted_BeforeAllTalkStarts()
    {
        var ready = E2eAllTalkStub.ReadyFile(_root);
        Directory.CreateDirectory(Path.GetDirectoryName(ready)!);
        File.WriteAllText(ready, " ");
        bool? readyAtStart = null;
        AlltalkInstanceType? typeAtStart = null;
        bool? localAtStart = null;
        _onAllTalkStart = () =>
        {
            readyAtStart = File.Exists(ready);
            typeAtStart = _config.Alltalk.InstanceType;
            localAtStart = _config.Alltalk.LocalInstall;
        };

        await Scenario().RunAsync(Ctx(), Soon());

        Assert.False(readyAtStart);
        Assert.Equal(AlltalkInstanceType.Local, typeAtStart);
        Assert.True(localAtStart);
    }

    [Fact]
    public async Task PortStillOpenAfterTheSwitch_Fails_EvenThoughTheEkStartClosesIt()
    {
        _stopClosesPort = false;

        var r = await Scenario().RunAsync(Ctx(), Soon());

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.StartsWith("AllTalk port 7851 still open 30 s after the switch to EchokrauTTS |", r.Detail);
        AssertEverythingPutBack();
    }

    [Fact]
    public async Task ProcessesLeftAfterTheSwitch_Fail()
    {
        _stopKillsProcess = false;

        var r = await Scenario().RunAsync(Ctx(), Soon());

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.StartsWith("2 process(es) naming the stub folder left; 1 installer process(es) started with 'start' left |", r.Detail);
        AssertEverythingPutBack();
    }

    [Fact]
    public async Task AllTalkStillRunningAfterTheSwitch_Fails_AndIsStoppedInFinally()
    {
        _stopEndsRunning = false;
        _stopClosesPort = false;
        _stopKillsProcess = false;
        var stops = 0;
        _allTalk.Setup(a => a.StopInstance(It.IsAny<EKEventId>())).Callback(() =>
        {
            if (++stops > 1) { _allTalkRunning = false; _allTalkPort = false; _processes = new E2eAllTalkProcesses(0, 0); }
        });

        var r = await Scenario().RunAsync(Ctx(), Soon());

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.StartsWith("AllTalk still running 30 s after the switch to EchokrauTTS; AllTalk port 7851 still open", r.Detail);
        Assert.False(_allTalkRunning);
    }

    [Fact]
    public async Task EkNotReadyAfterTheSwitch_FailsWithItsOwnText()
    {
        _ekStartWorks = false;

        var r = await Scenario().RunAsync(Ctx(), Soon());

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.StartsWith("EchokrauTTS not ready after the switch: alltalk-switch:ek failed after", r.Detail);
        Assert.Contains("wrapper crashed", r.Detail);
        Assert.False(Directory.Exists(StubFolder));
    }

    [Fact]
    public async Task StubNeverReady_Fails_NotesTheMissingTimeout_AndSwitchesBack()
    {
        _allTalkStarts = false;

        var r = await Scenario().RunAsync(Ctx(), Soon());

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.StartsWith("AllTalk stub not ready within 60 s (AlltalkInstanceService.StartInstance polls Ready.txt "
            + "without a timeout, an existing limitation)", r.Detail);
        AssertEverythingPutBack();
    }

    [Fact]
    public async Task RealAllTalkWithoutMarker_IsSkipped_AndLeftAlone()
    {
        Directory.CreateDirectory(StubFolder);
        File.WriteAllText(Path.Join(StubFolder, "script.py"), "real");

        var r = await Scenario().RunAsync(Ctx(), Soon());

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Contains("exists without EkE2E.marker", r.Detail);
        Assert.Equal("real", File.ReadAllText(Path.Join(StubFolder, "script.py")));
        Assert.Empty(_state.CreatedIds);
        Assert.Empty(_state.TouchedOptions);
        _voiceSync.Verify(v => v.SwitchEngine(It.IsAny<TTSBackends>()), Times.Never);
    }

    [Fact]
    public async Task NoVenvPython_IsSkipped()
    {
        Directory.Delete(Path.Join(_root, "echokrautts"), true);
        var r = await Scenario().RunAsync(Ctx(), Soon());
        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Equal("No python.exe under echokrautts\\.venv*\\Scripts for the AllTalk stub.", r.Detail);
        _voiceSync.Verify(v => v.SwitchEngine(It.IsAny<TTSBackends>()), Times.Never);
    }

    [Fact]
    public async Task RemoteAllTalkUrl_IsSkipped()
    {
        _config.Alltalk.BaseUrl = "http://192.0.2.10:7851";
        var r = await Scenario().RunAsync(Ctx(), Soon());
        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Equal("AllTalk URL 'http://192.0.2.10:7851' is not loopback.", r.Detail);
    }

    [Fact]
    public async Task NoRunningLocalEk_IsSkipped()
    {
        _ekRunning = false;
        var r = await Scenario().RunAsync(Ctx(), Soon());
        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Equal("Needs a running local EchokrauTTS engine.", r.Detail);
        Assert.False(Directory.Exists(StubFolder));
    }

    [Fact]
    public void RestoreAllTalkOptions_PutsTheMarkedOriginalsBack_AndDropsTheMark()
    {
        _state.Marks[AllTalkSwitchScenario.OriginalMark] = "{\"InstanceType\":\"Remote\",\"LocalInstall\":true}";
        _config.Alltalk.InstanceType = AlltalkInstanceType.Local;
        _config.Alltalk.LocalInstall = false;

        Assert.True(AllTalkSwitchScenario.RestoreAllTalkOptions(_state, _config));

        Assert.Equal(AlltalkInstanceType.Remote, _config.Alltalk.InstanceType);
        Assert.True(_config.Alltalk.LocalInstall);
        Assert.False(_state.Marks.ContainsKey(AllTalkSwitchScenario.OriginalMark));
        Assert.False(AllTalkSwitchScenario.RestoreAllTalkOptions(_state, _config));
    }

    [Theory]
    [InlineData(false, false, 0, 0, "")]
    [InlineData(true, false, 0, 0, "AllTalk still running 30 s after the switch to EchokrauTTS")]
    [InlineData(false, true, 0, 0, "AllTalk port 7851 still open 30 s after the switch to EchokrauTTS")]
    [InlineData(false, false, 1, 0, "1 process(es) naming the stub folder left")]
    [InlineData(false, false, 0, 3, "3 installer process(es) started with 'start' left")]
    public void JudgeStop_NamesEveryLeftover(bool running, bool portOpen, int stub, int installers, string expected) =>
        Assert.Equal(expected, string.Join("; ",
            AllTalkSwitchScenario.JudgeStop(new AllTalkSwitchScenario.StopSnapshot(running, portOpen, new E2eAllTalkProcesses(stub, installers)), Port)));
}
