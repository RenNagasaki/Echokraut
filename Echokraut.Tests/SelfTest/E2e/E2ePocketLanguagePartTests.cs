using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Services;
using Echokraut.Services.SelfTest;
using Echokraut.Services.SelfTest.E2e;
using Echokraut.Services.SelfTest.E2e.Stages;
using Echotools.Logging.DataClasses;
using Moq;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

public class E2ePocketLanguagePartTests
{
    private const string FallbackLine =
        "[2026-12-07 10:00:01.000] {\"event\":\"warning\",\"message\":\"pas de modèle à 6 couches pour 'fr', utilisation de 24 couches\",\"key\":\"pocket.layers_fallback\"}";

    private static readonly string JaRefusal = EchokrauTtsInstanceService.LanguageBlockedStatus("Pocket TTS", "ja");

    private readonly Configuration _config = new() { EchokrauTts = { TtsEngine = "pocket" } };
    private readonly Mock<IEchokrauTtsInstanceService> _engine = new();
    private readonly Mock<IBackendService> _backend = new();
    private readonly Mock<INpcDataService> _npcData = new();
    private readonly Mock<IE2eWrapperHttp> _http = new();
    private readonly FakeLog _log = new();
    private readonly E2eState _state = E2eStateStoreTests.State();
    private readonly List<string?> _overrides = [];
    private readonly List<string> _texts = [];
    private string? _override;
    private bool _running = true;
    private string _failure = "";
    private bool _emitFallback = true;
    private bool _ignoreJaBlock;
    private long _audioBytes = 4800;

    public E2ePocketLanguagePartTests()
    {
        _state.ConfigIsE2e = true;
        _state.StageResults.Add(new E2eStageReport(EngineStage.PartId("pocket"), SelfTestOutcome.Pass, "ok", 1));
        _engine.SetupGet(e => e.AvailableEngines).Returns([new TtsEngineInfo { Id = "pocket", Name = "Pocket TTS" }]);
        _engine.SetupGet(e => e.InstanceRunning).Returns(() => _running);
        _engine.SetupGet(e => e.CurrentInstallStatus).Returns("");
        _engine.SetupGet(e => e.LaunchFailure).Returns(() => _failure);
        _engine.SetupGet(e => e.ConfiguredEngineBlockedByLanguage).Returns(() => _override == "ja" && !_ignoreJaBlock);
        _engine.Setup(e => e.SetClientLanguageOverride(It.IsAny<string?>())).Callback((string? c) =>
        {
            _override = c;
            _overrides.Add(c);
        });
        _engine.Setup(e => e.SetPocketLayers(It.IsAny<int>())).Callback((int l) =>
        {
            if (_config.EchokrauTts.PocketLayersEffective == l) return;
            _config.EchokrauTts.PocketLayers = l;
            if (_running) Start();
        });
        _engine.Setup(e => e.StopInstance(It.IsAny<EKEventId>())).Callback(() => _running = false);
        _engine.Setup(e => e.StartInstance()).Callback(Start);
        _backend.Setup(b => b.IsBackendReachableAsync()).ReturnsAsync(true);
        _npcData.Setup(n => n.GetEchokrautVoices()).Returns(() =>
            [new EchokrautVoice { IsEnabled = true, IsDefault = true, BackendVoice = "Female_All_NPC001" }]);
        _http.Setup(h => h.StartTtsAsync(It.IsAny<string>(), It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string text, bool _, CancellationToken _) =>
            {
                _texts.Add(text);
                return new FakeCall(_audioBytes);
            });
    }

    /// <summary>Like <c>Launch</c>: the language block returns before anything starts, else the installer logs its Mode line.</summary>
    private void Start()
    {
        _failure = "";
        if (_override == "ja" && !_ignoreJaBlock)
        {
            _failure = JaRefusal;
            return;
        }
        var language = _override ?? "de";
        var layers = _config.EchokrauTts.PocketLayersArg;
        _log.Lines.Add($"[2026-12-07 10:00:00.000] Mode: echokrautts | language={language} | ttsBackend=pocket | pocketLayers={layers}");
        if (_emitFallback && language == "fr" && layers == "6") _log.Lines.Add(FallbackLine);
        _running = true;
    }

    private E2ePocketLanguagePart Part() =>
        new(_engine.Object, _config, new E2eEngineWait(_engine.Object, _backend.Object, _npcData.Object, TimeSpan.FromMilliseconds(1)),
            _http.Object, _ => _log, _npcData.Object, portOpen: (_, _) => Task.FromResult(_running),
            readyWait: TimeSpan.FromSeconds(5), portWait: TimeSpan.FromSeconds(5), pollInterval: TimeSpan.FromMilliseconds(1));

    private E2eContext Ctx() => new(_state, () => { }, _ => { });

    [Fact]
    public async Task Run_FrFallsBackAndJaIsRefused_Passes_AndPutsEverythingBack()
    {
        _config.EchokrauTts.PocketDecodeSteps24 = 8;

        var r = await Part().RunAsync(Ctx(), CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal(
            "fr: Mode language=fr pocketLayers=6, key pocket.layers_fallback, French line 4800 B; " +
            $"ja: refused before the start ({JaRefusal}), no Mode line, port closed; " +
            "put back: 24 layers, steps 8/4, client language, restarted", r.Detail);
        Assert.Equal(new string?[] { "fr", "ja", null }, _overrides);
        Assert.Equal((24, 8, 4), (_config.EchokrauTts.PocketLayers, _config.EchokrauTts.PocketDecodeSteps24, _config.EchokrauTts.PocketDecodeSteps6));
        Assert.True(_running);
        Assert.EndsWith("| language=de | ttsBackend=pocket | pocketLayers=24", _log.Lines[^1]);
        Assert.False(_state.Marks.ContainsKey(E2ePocketLanguagePart.OriginalMark));
        Assert.StartsWith(Constants.TESTMESSAGEFR, Assert.Single(_texts));
        Assert.Contains(_state.Request.Id, _texts[0]);
    }

    [Fact]
    public async Task Run_WritesTheMarkBeforeTheFirstChange()
    {
        _config.EchokrauTts.PocketLayers = 24;
        _config.EchokrauTts.PocketDecodeSteps24 = 1;
        string? markAtFirstOverride = null;
        _engine.Setup(e => e.SetClientLanguageOverride(It.IsAny<string?>())).Callback((string? c) =>
        {
            markAtFirstOverride ??= _state.Marks.GetValueOrDefault(E2ePocketLanguagePart.OriginalMark);
            _override = c;
        });

        await Part().RunAsync(Ctx(), CancellationToken.None);

        Assert.Equal("24|1|4", markAtFirstOverride);
    }

    [Fact]
    public async Task Run_EnginePocketDidNotPass_SkipsWithoutTouchingAnything()
    {
        _state.StageResults.Clear();
        _state.StageResults.Add(new E2eStageReport(EngineStage.PartId("pocket"), SelfTestOutcome.Fail, "boom", 1));

        var r = await Part().RunAsync(Ctx(), CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.Equal("Engine pocket did not pass in this run.", r.Detail);
        Assert.Empty(_overrides);
        Assert.Empty(_log.Lines);
        Assert.False(_state.Marks.ContainsKey(E2ePocketLanguagePart.OriginalMark));
    }

    [Fact]
    public async Task Run_NoFallbackEvent_Fails_AndStillPutsEverythingBack()
    {
        _emitFallback = false;

        var r = await Part().RunAsync(Ctx(), CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.StartsWith("fr: no NDJSON event with key pocket.layers_fallback after the restart", r.Detail);
        Assert.Null(_overrides[^1]);
        Assert.Equal(24, _config.EchokrauTts.PocketLayersEffective);
        Assert.True(_running);
    }

    [Fact]
    public async Task Run_JaStartsAnyway_Fails()
    {
        _ignoreJaBlock = true;

        var r = await Part().RunAsync(Ctx(), CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("ja: the start was not blocked by the language", r.Detail);
        Assert.Contains("ja: the installer started anyway (1 Mode line after the mark)", r.Detail);
        Assert.Contains("ja: port still answers after the refused start", r.Detail);
    }

    [Fact]
    public async Task Run_PortStaysOpenAfterTheStop_FailsBeforeAnyLanguageChange_AndPutsBack()
    {
        var part = new E2ePocketLanguagePart(_engine.Object, _config,
            new E2eEngineWait(_engine.Object, _backend.Object, _npcData.Object, TimeSpan.FromMilliseconds(1)),
            _http.Object, _ => _log, _npcData.Object, portOpen: (_, _) => Task.FromResult(true),
            readyWait: TimeSpan.FromSeconds(5), portWait: TimeSpan.Zero, pollInterval: TimeSpan.FromMilliseconds(1));

        var r = await part.RunAsync(Ctx(), CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.StartsWith("fr: port 8765 still answers after stopping the engine", r.Detail);
        Assert.Equal(new string?[] { null }, _overrides);
        Assert.True(_running);
    }

    [Fact]
    public async Task Run_EmptyFrenchAnswer_Fails()
    {
        _audioBytes = 0;

        var r = await Part().RunAsync(Ctx(), CancellationToken.None);

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.StartsWith("fr: the French line has no audio", r.Detail);
    }

    // -- Judge --

    private static E2ePocketLanguagePart.Facts PassingFacts() => new(
        FrMode: E2eInstallerLog.ParseMode("Mode: echokrautts | language=fr | ttsBackend=pocket | pocketLayers=6"),
        FrKeys: new HashSet<string> { "step.deps_installed", E2ePocketLanguagePart.FallbackKey },
        FrAudioBytes: 4800,
        FrGenerationError: null,
        JaBlocked: true,
        JaFailure: JaRefusal,
        JaExpectedFailure: JaRefusal,
        JaModeLines: 0,
        JaPortOpen: false);

    [Fact]
    public void Judge_FrFallbackAndJaRefusal_Passes()
    {
        var r = E2ePocketLanguagePart.Judge(PassingFacts());

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Equal("fr: Mode language=fr pocketLayers=6, key pocket.layers_fallback, French line 4800 B; " +
                     $"ja: refused before the start ({JaRefusal}), no Mode line, port closed", r.Detail);
    }

    [Fact]
    public void Judge_FallbackKeyMissing_Fails()
    {
        var r = E2ePocketLanguagePart.Judge(PassingFacts() with { FrKeys = new HashSet<string> { "step.deps_installed" } });

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("fr: no NDJSON event with key pocket.layers_fallback after the restart", r.Detail);
    }

    [Fact]
    public void Judge_ModeLineWithAnotherLanguage_Fails()
    {
        var r = E2ePocketLanguagePart.Judge(PassingFacts() with
        {
            FrMode = E2eInstallerLog.ParseMode("Mode: echokrautts | language=de | ttsBackend=pocket | pocketLayers=6"),
        });

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("fr: installer log language=de, expected fr", r.Detail);
    }

    [Fact]
    public void Judge_NoModeLine_Fails()
    {
        var r = E2ePocketLanguagePart.Judge(PassingFacts() with { FrMode = null });

        Assert.Equal("fr: no installer Mode line after the restart", r.Detail);
    }

    [Fact]
    public void Judge_JaStartedAnyway_Fails()
    {
        var r = E2ePocketLanguagePart.Judge(PassingFacts() with { JaBlocked = false, JaFailure = "", JaModeLines = 1, JaPortOpen = true });

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal("ja: the start was not blocked by the language; " +
                     $"ja: launch failure '', expected '{JaRefusal}'; " +
                     "ja: the installer started anyway (1 Mode line after the mark); " +
                     "ja: port still answers after the refused start", r.Detail);
    }

    [Fact]
    public void Judge_JaWrongStatus_Fails()
    {
        var r = E2ePocketLanguagePart.Judge(PassingFacts() with { JaFailure = "Download URL missing" });

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Equal($"ja: launch failure 'Download URL missing', expected '{JaRefusal}'", r.Detail);
    }

    [Fact]
    public void Judge_GenerationRefused_FailsWithTheReason()
    {
        var r = E2ePocketLanguagePart.Judge(PassingFacts() with { FrAudioBytes = 0, FrGenerationError = "the wrapper refused /tts" });

        Assert.Equal("fr: the French line has no audio (the wrapper refused /tts)", r.Detail);
    }

    private sealed class FakeLog : IE2eWrapperLog
    {
        public readonly List<string> Lines = [];
        public long Mark() => Lines.Count;
        public IReadOnlyList<string> Since(long mark) => Lines.Skip((int)mark).ToList();
    }

    private sealed class FakeCall(long bytes) : IE2eTtsCall
    {
        public string Cache => "bypass";
        public string JobId => "j1";
        public long BytesRead { get; private set; }
        public long? FirstByteMs => 10;

        public Task<string> ReadToEndAsync(CancellationToken ct)
        {
            BytesRead = bytes;
            return Task.FromResult("hash");
        }

        public void Dispose() { }
    }
}
