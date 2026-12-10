using Echokraut.Enums;
using Microsoft.Extensions.Time.Testing;
using System.Linq;
using System.IO.Compression;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Services;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Echotools.Logging.Services;
using Moq;
using Xunit;

namespace Echokraut.Tests;

/// <summary>
/// EchokrauTtsInstanceService: a stop ends the local wrapper in every state (race with the launch thread, installer
/// pipe stop, sweep of what an earlier plugin load left behind). Plan docs/plans/2026-12-04-reload-robustness.md.
/// </summary>
public class EchokrauTtsInstanceServiceStopTests : IDisposable
{
    private static readonly EKEventId Ev = new(0, TextSource.Backend);
    private readonly Configuration _config = new();
    private readonly string _root;
    private readonly string _installerDir;
    private readonly Mock<ILogService> _log = new();
    private readonly FakeSweeper _sweeper = new();
    private readonly FakePipe _pipe = new();
    private readonly List<string> _order = [];

    public EchokrauTtsInstanceServiceStopTests()
    {
        // No dashes: the install path validation refuses them.
        _root = _config.TtsInstallRoot = Path.Join(Path.GetTempPath(), "ek_stopsweep_" + Guid.NewGuid().ToString("N"));
        _config.InstalledInstallerVersion = "1.3.3.0";
        _installerDir = Path.Join(_config.TtsInstallRoot, LocalInstallerProvisioner.InstallerFolderName);
        Directory.CreateDirectory(_installerDir);
        File.WriteAllText(Path.Join(_installerDir, LocalInstallerProvisioner.InstallerExeName), "");
        _sweeper.Order = _order;
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Marker => Path.Join(_installerDir, EchokrauTtsInstanceService.OwnerMarkerFileName);

    private EchokrauTtsInstanceService Service(Func<EchokrauTtsInstanceService, IWrapperProcess> start, string? testZip = null,
        HttpMessageHandler? shutdown = null, TimeProvider? time = null)
    {
        var urls = new Mock<IRemoteUrlService>();
        urls.SetupGet(u => u.Urls).Returns(new RemoteUrlsData { EchokrauTtsVersion = "0.0.2.0", InstallerVersion = "1.3.3.0" });
        var client = new Mock<IClientState>();
        client.SetupGet(c => c.ClientLanguage).Returns(ClientLanguage.German);
        var catalog = new Mock<ITtsEngineCatalogService>();
        catalog.SetupGet(c => c.Engines).Returns(new List<TtsEngineInfo>());
        EchokrauTtsInstanceService? service = null;
        service = new EchokrauTtsInstanceService(_log.Object, _config, urls.Object, client.Object,
            new Mock<IVoicePackService>().Object, catalog.Object, testWrapperZipPath: testZip, isWindows: true,
            startProcess: _ => { _order.Add("start"); return start(service!); },
            shutdownClient: new HttpClient(shutdown ?? new OkHandler()), timeProvider: time, sweeper: _sweeper, installerPipe: _pipe);
        return service;
    }

    [Fact]
    public async Task StopRightAfterTheInstallerStarted_KillsIt_AndSweeps()
    {
        var process = new StopProcess();
        var service = Service(s => { s.StopInstance(Ev); return process; });

        service.StartInstance();
        await service.LastRun!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(process.Killed);
        Assert.True(process.Disposed);
        Assert.Equal(new[] { "start", "sweep" }, _order);
        Assert.False(File.Exists(Marker));
        Assert.False(service.InstanceStarting);
        Assert.False(service.Installing);
        _log.Verify(l => l.Error(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<EchoEventId>()), Times.Never);
    }

    [Fact]
    public async Task StopBeforeTheInstallerStarts_NeverStartsOne()
    {
        File.WriteAllText(Marker, "{}");
        EchokrauTtsInstanceService? service = null;
        _sweeper.During = () => service!.StopInstance(Ev);
        service = Service(_ => new StopProcess());

        service.StartInstance();
        await service.LastRun!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.DoesNotContain("start", _order);
        Assert.False(service.InstanceStarting);
    }

    [Fact]
    public async Task TestInstall_SweepsBeforeExtracting_AndAStopBeforeEnsureInstallerStartsNothing()
    {
        File.WriteAllText(Marker, "{}");
        var zip = Path.Join(_root, "wrapper.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            archive.CreateEntry("engines.json");
        EchokrauTtsInstanceService? service = null;
        _log.Setup(l => l.Info("ExtractTestZip", "Test wrapper extracted", It.IsAny<EchoEventId>()))
            .Callback(() => { _order.Add("extracted"); service!.StopInstance(Ev); });
        service = Service(_ => new StopProcess(), zip);

        service.InstallTestWrapper();
        await service.LastRun!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(new[] { "sweep", "extracted" }, _order.Take(2));
        Assert.DoesNotContain("start", _order);
        Assert.False(service.InstanceStarting);
        Assert.False(service.Installing);
    }

    [Fact]
    public async Task StopWithAShutdownThatNeverAnswers_GivesUpAfterTheBudget_AndKills()
    {
        var time = new FakeTimeProvider();
        var process = new StopProcess();
        var service = Service(_ => process, shutdown: new HangingHandler(time, EchokrauTtsInstanceService.ShutdownBudget), time: time);
        process.DuringFirstWait = () => service.StopInstance(Ev);

        service.StartInstance();
        await service.LastRun!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(process.Killed);
        Assert.False(service.InstanceStopping);
    }

    [Fact]
    public async Task StopRightAfterStartInstanceReturns_LeavesNoInstallerRunning_WhereverTheLaunchThreadWas()
    {
        var process = new StopProcess();
        var service = Service(_ => process);

        service.StartInstance();
        service.StopInstance(Ev);
        if (service.LastRun is { } run) await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(!_order.Contains("start") || process.Killed);
        Assert.False(service.InstanceStarting);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stop_AsksOurInstallerOverThePipe_ThenKillsWhatIsLeft(bool pipeAnswered)
    {
        _pipe.Result = pipeAnswered;
        var process = new StopProcess { Id = 7331 };
        var service = Service(_ => process);
        process.DuringFirstWait = () => service.StopInstance(Ev);

        service.StartInstance();
        await service.LastRun!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(new[] { 7331 }, _pipe.Pids);
        Assert.Equal(pipeAnswered, process.TimedWaits.Contains((int)EchokrauTtsInstanceService.InstallerExitBudget.TotalMilliseconds));
        Assert.True(process.Killed);
        Assert.Equal(new[] { "start", "sweep" }, _order);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public void StopWithNothingTracked_SweepsOnlyWhenAnEarlierLoadLeftItsMarker()
    {
        var service = Service(_ => new StopProcess());

        service.StopInstance(Ev);
        Assert.Empty(_sweeper.Roots);

        File.WriteAllText(Marker, "{}");
        service.StopInstance(Ev);
        Assert.Equal(new[] { _config.TtsInstallRoot }, _sweeper.Roots);
        Assert.Equal(new[] { EchokrauTtsInstanceService.StopSweepBudget }, _sweeper.Budgets);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public void FailedSweep_KeepsTheMarker_SoTheNextStopTriesAgain()
    {
        File.WriteAllText(Marker, "{}");
        _sweeper.Result = false;

        Service(_ => new StopProcess()).StopInstance(Ev);

        Assert.True(File.Exists(Marker));
    }

    [Fact]
    public void StopWithoutInstallRoot_DoesNotSweep()
    {
        _config.TtsInstallRoot = "";

        Service(_ => new StopProcess()).StopInstance(Ev);

        Assert.Empty(_sweeper.Roots);
    }

    [Fact]
    public async Task Start_SweepsALeftoverBeforeTheInstallerRuns_AndMarksItsOwnInstaller()
    {
        File.WriteAllText(Marker, "{}");
        var process = new StopProcess { Id = 5150 };
        var service = Service(_ =>
        {
            Assert.False(File.Exists(Marker));
            return process;
        });
        process.DuringFirstWait = () =>
        {
            Assert.Equal("{\"installerPid\": 5150}", File.ReadAllText(Marker));
            service.StopInstance(Ev);
        };

        service.StartInstance();
        await service.LastRun!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(new[] { "sweep", "start", "sweep" }, _order);
        Assert.Equal(EchokrauTtsInstanceService.PreStartSweepBudget, _sweeper.Budgets[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CustomDataInstall_SweepsALeftoverBeforeTheInstallerRuns_AndAStopIsNoSuccess(bool restartAfterwards)
    {
        File.WriteAllText(Marker, "{}");
        _config.EchokrauTts.AutoStartLocalInstance = restartAfterwards;
        _config.EchokrauTts.CustomVoicesUrl = "https://example.org/voices.zip";
        var process = new StopProcess();
        var service = Service(_ => process);
        process.DuringFirstWait = () => service.StopInstance(Ev);
        process.ExitAtOnce = true;

        service.InstallCustomData(Ev);
        await service.LastRun!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("sweep", _order[0]);
        Assert.Equal("start", _order[1]);
        Assert.Equal(EchokrauTtsInstanceService.ExitStatus(WrapperLaunchMode.Install, null, stoppedOnPurpose: true), service.CurrentInstallStatus);
        Assert.False(service.Installing);
        _log.Verify(l => l.Info(It.IsAny<string>(), "Custom data installed", It.IsAny<EchoEventId>()), Times.Never);
    }

    [Fact]
    public async Task StopWhileTheLaunchThreadDisposesTheProcess_StopsWithoutAnError()
    {
        var process = new StopProcess();
        _pipe.Result = true;
        // The installer exits on the pipe message and the launch thread releases its handle at that moment.
        _pipe.During = process.Dispose;
        var service = Service(_ => process);
        process.DuringFirstWait = () => service.StopInstance(Ev);

        service.StartInstance();
        await service.LastRun!.WaitAsync(TimeSpan.FromSeconds(30));

        _log.Verify(l => l.Error("StopInstance", It.IsAny<string>(), It.IsAny<EchoEventId>()), Times.Never);
        Assert.Equal(new[] { "start", "sweep" }, _order);
    }

    private sealed class FakeSweeper : IWrapperProcessSweeper
    {
        public List<string> Order = [];
        public readonly List<string> Roots = [];
        public readonly List<TimeSpan> Budgets = [];
        public Action? During;
        public bool Result = true;

        public bool Sweep(string installRoot, TimeSpan budget, EKEventId eventId)
        {
            lock (Roots)
            {
                Order.Add("sweep");
                Roots.Add(installRoot);
                Budgets.Add(budget);
            }
            var during = During;
            During = null;
            during?.Invoke();
            return Result;
        }
    }

    private sealed class FakePipe : IInstallerPipe
    {
        public readonly List<int> Pids = [];
        public bool Result;
        public Action? During;

        public bool TryShutdown(int installerProcessId, TimeSpan connectTimeout)
        {
            Pids.Add(installerProcessId);
            During?.Invoke();
            return Result;
        }
    }

    /// <summary>An installer that waits for ready until stopped; behaves like a disposed Process after Dispose.</summary>
    private sealed class StopProcess : IWrapperProcess
    {
        private readonly ManualResetEventSlim _exited = new();
        private int _waits;
        public Action? DuringFirstWait;
        public bool ExitAtOnce;
        public readonly List<int> TimedWaits = [];
        public bool Killed { get; private set; }
        public bool Disposed { get; private set; }

        private int _id = 4242;
        public int Id { get => Check(_id); init => _id = value; }
        public bool HasExited => Check(_exited.IsSet);

        public bool WaitForExit(int milliseconds)
        {
            Check(0);
            TimedWaits.Add(milliseconds);
            if (Interlocked.Increment(ref _waits) == 1) { DuringFirstWait?.Invoke(); return ExitAtOnce; }
            return _exited.IsSet;
        }

        public void WaitForExit()
        {
            Check(0);
            if (Interlocked.Increment(ref _waits) == 1) DuringFirstWait?.Invoke();
            _exited.Wait();
        }

        public void Kill() { Check(0); Killed = true; _exited.Set(); }

        public void Dispose() => Disposed = true;

        private T Check<T>(T value) =>
            Disposed ? throw new InvalidOperationException("No process is associated with this object.") : value;
    }

    /// <summary>A /shutdown that never answers; it moves the fake clock past the budget once the request is out.</summary>
    private sealed class HangingHandler(FakeTimeProvider time, TimeSpan advance) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            time.Advance(advance);
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class OkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }
}
