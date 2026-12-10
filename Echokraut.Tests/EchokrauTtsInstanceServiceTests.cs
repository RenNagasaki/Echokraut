using Echokraut.Helper.Functional;
using Echokraut.Localization;
using Dalamud.Game;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Services;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Echotools.Logging.Services;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace Echokraut.Tests;

/// <summary>
/// EchokrauTtsInstanceService: where StopInstance sends /shutdown. Before the fix it posted to
/// BaseUrl, which after a Local -> Remote switch names the remote server, so the plugin shut down a
/// server it never started.
/// </summary>
public class EchokrauTtsInstanceServiceTests
{
    [Theory]
    [InlineData(8765, "/shutdown", "http://127.0.0.1:8765/shutdown")]
    [InlineData(9000, "shutdown", "http://127.0.0.1:9000/shutdown")]
    public void LocalShutdownUrl_AlwaysLoopback(int port, string path, string expected)
    {
        Assert.Equal(expected, EchokrauTtsInstanceService.LocalShutdownUrl(port, path));
    }

    // ── SelectWrapperReleaseAsync (E2E request wrapperVersion, plan › B8) ──

    private const string LatestUrl = "https://api.github.com/repos/o/Echokrautts/releases/latest";

    private sealed class ReleaseHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public readonly List<string> Urls = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private static string Release(string tag) =>
        $$"""{ "tag_name": "{{tag}}", "assets": [ { "name": "EchokrauTTS.zip", "browser_download_url": "https://github.com/o/Echokrautts/releases/download/{{tag}}/EchokrauTTS.zip" } ] }""";

    private static EchokrauTtsInstanceService Service(ReleaseHandler handler, Configuration? config = null)
    {
        var urls = new Mock<IRemoteUrlService>();
        urls.SetupGet(u => u.Urls).Returns(new RemoteUrlsData { EchokrauTtsReleasesUrl = LatestUrl, EchokrauTtsVersion = "0.0.2.0" });
        return new EchokrauTtsInstanceService(new Mock<ILogService>().Object, config ?? new Configuration(), urls.Object,
            new Mock<IClientState>().Object, new Mock<IVoicePackService>().Object, new Mock<ITtsEngineCatalogService>().Object,
            releaseClient: new HttpClient(handler), isWindows: true);
    }

    [Fact]
    public async Task SelectWrapperRelease_AsksForThatTag_AndTheInstallRecordsIt()
    {
        var handler = new ReleaseHandler(HttpStatusCode.OK, Release("0.0.1.9"));
        var service = Service(handler);

        Assert.Null(await service.SelectWrapperReleaseAsync("0.0.1.9"));

        Assert.Equal(["https://api.github.com/repos/o/Echokrautts/releases/tags/0.0.1.9"], handler.Urls);
        Assert.Equal("0.0.1.9", service.LatestWrapperVersion);
        // The check afterwards must still be possible: the button keeps offering it.
        Assert.Equal(WrapperUpdateState.NotChecked, service.UpdateState);
    }

    [Fact]
    public async Task SelectWrapperRelease_OtherTagInTheAnswer_IsRefusedAndKeepsTheBaseline()
    {
        var service = Service(new ReleaseHandler(HttpStatusCode.OK, Release("0.0.2.0")));

        var error = await service.SelectWrapperReleaseAsync("0.0.1.9");

        Assert.Equal("GitHub answered release 0.0.2.0 for 0.0.1.9", error);
        Assert.Equal("0.0.2.0", service.LatestWrapperVersion);
    }

    [Fact]
    public async Task SelectWrapperRelease_UnknownTag_NamesTheStatus()
    {
        var service = Service(new ReleaseHandler(HttpStatusCode.NotFound, "{}"));

        Assert.Equal("release 9.9.9.9: GitHub returned 404", await service.SelectWrapperReleaseAsync("9.9.9.9"));
        Assert.Equal("0.0.2.0", service.LatestWrapperVersion);
    }

    [Fact]
    public async Task CheckForWrapperUpdate_AfterASelectedOldRelease_OffersTheLatest()
    {
        var handler = new ReleaseHandler(HttpStatusCode.OK, Release("0.0.2.0"));
        var config = new Configuration { EchokrauTts = { LocalInstall = true, InstalledWrapperVersion = "0.0.1.9" } };
        var service = Service(handler, config);

        await service.CheckForWrapperUpdateAsync();

        Assert.Equal(WrapperUpdateState.UpdateAvailable, service.UpdateState);
        Assert.Equal("0.0.2.0", service.LatestWrapperVersion);
        Assert.Equal([LatestUrl], handler.Urls);
    }

    // ── Engine without a model for the game language (Pocket + Japanese client) ──

    // Never written: both the guard and the missing-URL check return before anything touches the disk.
    // No dashes/spaces, the install path validation refuses those.
    private static readonly string InstallRoot = System.OperatingSystem.IsWindows() ? @"C:\EkLanguageGuard" : "/EkLanguageGuard";

    private static EchokrauTtsInstanceService LanguageService(ClientLanguage language, string engine)
    {
        var urls = new Mock<IRemoteUrlService>();
        urls.SetupGet(u => u.Urls).Returns(new RemoteUrlsData { EchokrauTtsVersion = "0.0.2.0" }); // no wrapper URL
        var client = new Mock<IClientState>();
        client.SetupGet(c => c.ClientLanguage).Returns(language);
        var catalog = new Mock<ITtsEngineCatalogService>();
        catalog.SetupGet(c => c.Engines).Returns(new List<TtsEngineInfo>
        {
            new() { Id = "xtts", Name = "XTTS", MinVersion = "0.0.0.1" },
            new() { Id = "pocket", Name = "Pocket TTS", MinVersion = "0.0.2.0", Languages = ["de", "en", "es", "fr", "it", "pt"] },
        });
        var config = new Configuration { TtsInstallRoot = InstallRoot, EchokrauTts = { TtsEngine = engine } };
        return new EchokrauTtsInstanceService(new Mock<ILogService>().Object, config, urls.Object, client.Object,
            new Mock<IVoicePackService>().Object, catalog.Object, isWindows: true);
    }

    [Fact]
    public void Install_PocketOnJapaneseClient_IsRefusedWithTheReason_BeforeAnythingElse()
    {
        var service = LanguageService(ClientLanguage.Japanese, "pocket");

        service.Install();

        Assert.True(service.ConfiguredEngineBlockedByLanguage);
        Assert.Equal("ja", service.ClientLanguageCode);
        // Not the missing-URL status the next check would set: the guard stopped first.
        Assert.Equal(string.Format(Loc.S(EchokrauTtsInstanceService.LanguageBlockedFormat), "Pocket TTS", "ja"),
            service.CurrentInstallStatus);
        // The Backend tab and the E2E wait read the refusal from LaunchFailure, not from the localized status.
        Assert.Equal(service.CurrentInstallStatus, service.LaunchFailure);
        Assert.False(service.Installing);
        Assert.False(service.InstanceStarting);
    }

    [Theory]
    [InlineData(ClientLanguage.German, "pocket")]
    [InlineData(ClientLanguage.Japanese, "xtts")]
    public void Install_EngineWithAModelForTheLanguage_PassesTheGuard(ClientLanguage language, string engine)
    {
        var service = LanguageService(language, engine);

        service.Install();

        Assert.False(service.ConfiguredEngineBlockedByLanguage);
        Assert.Equal(Loc.S(EchokrauTtsInstanceService.DownloadUrlNotConfigured), service.CurrentInstallStatus);
        Assert.Equal(service.CurrentInstallStatus, service.LaunchFailure);
    }

    [Fact]
    public void Install_AfterARefusal_ReplacesTheEarlierReason()
    {
        var service = LanguageService(ClientLanguage.Japanese, "pocket");
        service.Install();
        Assert.Equal(string.Format(Loc.S(EchokrauTtsInstanceService.LanguageBlockedFormat), "Pocket TTS", "ja"), service.LaunchFailure);

        service.SwitchTtsBackend("xtts");
        service.Install();

        Assert.Equal(Loc.S(EchokrauTtsInstanceService.DownloadUrlNotConfigured), service.LaunchFailure);
    }

    // -- Client language override (E2E part options:pocket-language) --

    [Fact]
    public void LanguageOverride_JudgesTheBlockAgainstTheOverride_AndClearingRestoresTheClient()
    {
        var service = LanguageService(ClientLanguage.German, "pocket");

        service.SetClientLanguageOverride("ja");
        Assert.Equal("ja", service.ClientLanguageCode);
        Assert.True(service.ConfiguredEngineBlockedByLanguage);

        service.SetClientLanguageOverride("fr");
        Assert.Equal("fr", service.ClientLanguageCode);
        Assert.False(service.ConfiguredEngineBlockedByLanguage);

        service.SetClientLanguageOverride(null);
        Assert.Equal("de", service.ClientLanguageCode);
        Assert.False(service.ConfiguredEngineBlockedByLanguage);
    }

    [Fact]
    public void LanguageOverride_Ja_RefusesTheStartWithTheJaReason()
    {
        var service = LanguageService(ClientLanguage.German, "pocket");
        service.SetClientLanguageOverride("ja");

        service.StartInstance();

        Assert.Equal(string.Format(Loc.S(EchokrauTtsInstanceService.LanguageBlockedFormat), "Pocket TTS", "ja"), service.LaunchFailure);
    }

    [Fact]
    public void LanguageOverride_FrOnAJapaneseClient_PassesTheGuard()
    {
        var service = LanguageService(ClientLanguage.Japanese, "pocket");
        service.SetClientLanguageOverride("fr");

        service.Install();

        Assert.False(service.ConfiguredEngineBlockedByLanguage);
        Assert.Equal(Loc.S(EchokrauTtsInstanceService.DownloadUrlNotConfigured), service.LaunchFailure);
    }

    [Fact]
    public async Task ServeArguments_WithALanguageOverride_CarryItInSlot5()
    {
        using var h = new ReadyHarness();
        h.Service.SetClientLanguageOverride("fr");

        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        Assert.Equal("fr", Assert.Single(h.Starts)[5]);
    }

    [Fact]
    public async Task CustomDataArguments_WithALanguageOverride_CarryItInSlot7()
    {
        using var h = new ReadyHarness(configure: c =>
        {
            c.EchokrauTts.AutoStartLocalInstance = true;
            c.EchokrauTts.CustomVoicesUrl = "https://example.org/voices.zip";
        });
        h.Service.SetClientLanguageOverride("fr");

        h.Service.InstallCustomData(new EKEventId(0, TextSource.Backend));
        await h.WaitReadyAndProbed();

        var args = Assert.Single(h.Starts);
        Assert.Equal("installcustomdataek", args[0]);
        Assert.Equal("fr", args[7]);
    }

    [Fact]
    public async Task ServeArguments_OverrideCleared_CarryTheClientLanguageAgain()
    {
        using var h = new ReadyHarness();
        h.Service.SetClientLanguageOverride("fr");
        h.Service.SetClientLanguageOverride(null);

        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        Assert.Equal("de", Assert.Single(h.Starts)[5]);
    }

    [Fact]
    public void InstallStatusTexts_AreTranslated()
        => LocAssert.Translated([.. EchokrauTtsInstanceService.StatusKeys, .. InstallStatusText.Keys, .. AlltalkInstanceService.StatusKeys]);

    [Fact]
    public void LanguageBlockedTexts_AreTranslated()
        => LocAssert.Translated([EchokrauTtsInstanceService.LanguageBlockedFormat, TtsEngineAvailability.LanguageUnavailableFormat]);

    // --- Why a launch ended: the installer's error file (Error.EchokrauTTS.json) ---

    private static string WriteErrorFile(string content)
    {
        var dir = Directory.CreateTempSubdirectory("ek-launch-error-").FullName;
        var path = Path.Join(dir, EchokrauTtsInstanceService.ErrorFileName);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void ErrorFileName_IsTheOneTheInstallerWrites()
        => Assert.Equal("Error.EchokrauTTS.json", EchokrauTtsInstanceService.ErrorFileName);

    [Fact]
    public void ReadLaunchError_ReturnsTheWrappersMessage()
    {
        // Exactly what the installer's WrapperErrorFile.Write produces.
        var path = WriteErrorFile("{\"key\":\"boot.unsupported_language\",\"message\":\"Pocket TTS hat kein Modell für Sprache ja (verfügbar: de, en). Wähle eine andere Engine oder Sprache.\"}");

        Assert.Equal("Pocket TTS hat kein Modell für Sprache ja (verfügbar: de, en). Wähle eine andere Engine oder Sprache.",
            EchokrauTtsInstanceService.ReadLaunchError(path));
    }

    [Fact]
    public void ReadLaunchError_WithoutMessage_FallsBackToTheKey()
        => Assert.Equal("boot.unexpected",
            EchokrauTtsInstanceService.ReadLaunchError(WriteErrorFile("{\"key\":\"boot.unexpected\",\"message\":\"  \"}")));

    [Theory]
    [InlineData("{\"key\":\"\",\"message\":\"\"}")]
    [InlineData("{not json")]
    [InlineData("")]
    public void ReadLaunchError_UnusableFile_IsNull(string content)
        => Assert.Null(EchokrauTtsInstanceService.ReadLaunchError(WriteErrorFile(content)));

    [Fact]
    public void ReadLaunchError_NoFile_IsNull()
        => Assert.Null(EchokrauTtsInstanceService.ReadLaunchError(
            Path.Join(Path.GetTempPath(), Path.GetRandomFileName(), EchokrauTtsInstanceService.ErrorFileName)));

    [Theory]
    [InlineData(WrapperLaunchMode.Start)]
    [InlineData(WrapperLaunchMode.Install)]
    [InlineData(WrapperLaunchMode.Update)]
    public void ExitStatus_WithAReason_ShowsIt_InEveryMode(WrapperLaunchMode mode)
        => Assert.Equal(string.Format(Loc.S(EchokrauTtsInstanceService.LaunchFailedFormat), "kein Modell"),
            EchokrauTtsInstanceService.ExitStatus(mode, "kein Modell"));

    [Fact]
    public void ExitStatus_PlainStartWithoutReason_PointsAtTheInstallerLog()
        => Assert.Equal(Loc.S(EchokrauTtsInstanceService.StoppedWithoutReason),
            EchokrauTtsInstanceService.ExitStatus(WrapperLaunchMode.Start, null));

    [Fact]
    public void ExitStatus_InstallWithoutReason_SaysWhatDidNotComplete()
        => Assert.Equal(Loc.S(EchokrauTtsInstanceService.InstallIncomplete), EchokrauTtsInstanceService.ExitStatus(WrapperLaunchMode.Install, null));

    [Fact]
    public void ExitStatus_StoppedOnPurpose_IsNoFailure()
    {
        Assert.Equal(string.Empty, EchokrauTtsInstanceService.ExitStatus(WrapperLaunchMode.Start, "stale reason", stoppedOnPurpose: true));
        Assert.Equal(Loc.S(EchokrauTtsInstanceService.UpdateIncomplete),
            EchokrauTtsInstanceService.ExitStatus(WrapperLaunchMode.Update, "stale reason", stoppedOnPurpose: true));
    }

    [Fact]
    public void LaunchFailureTexts_AreTranslated()
        => LocAssert.Translated([EchokrauTtsInstanceService.LaunchFailedFormat, EchokrauTtsInstanceService.StoppedWithoutReason]);

    // --- Stop while "Starting...": the launch thread and StopInstance share the process ---

    /// <summary>Behaves like a real <see cref="System.Diagnostics.Process"/> after Dispose: every member throws.</summary>
    private sealed class FakeWrapperProcess : IWrapperProcess
    {
        public int Id { get; init; } = 4242;
        private readonly ManualResetEventSlim _exited = new();
        private volatile bool _disposed;
        public Action? DuringFirstWait;
        private int _waits;

        public bool Disposed => _disposed;

        public bool HasExited { get { ThrowIfDisposed(); return _exited.IsSet; } }

        public bool WaitForExit(int milliseconds)
        {
            ThrowIfDisposed();
            // The poll timed out and the user pressed Stop in that moment: report "still running".
            if (Interlocked.Increment(ref _waits) == 1) { DuringFirstWait?.Invoke(); return false; }
            return _exited.IsSet;
        }

        public void WaitForExit() { ThrowIfDisposed(); _exited.Wait(); }

        public void Kill() { ThrowIfDisposed(); _exited.Set(); }

        public void Dispose() => _disposed = true;

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new InvalidOperationException("No process is associated with this object.");
        }
    }

    private sealed class OkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    private static (EchokrauTtsInstanceService Service, FakeWrapperProcess Process, Mock<ILogService> Log)
        StopDuringStartService(Configuration config)
    {
        // No dashes: the install path validation refuses them.
        config.TtsInstallRoot = Path.Join(Path.GetTempPath(), "ek_stop_" + Guid.NewGuid().ToString("N"));
        config.InstalledInstallerVersion = "1.3.3.0";
        var installerDir = Path.Join(config.TtsInstallRoot, LocalInstallerProvisioner.InstallerFolderName);
        Directory.CreateDirectory(installerDir);
        File.WriteAllText(Path.Join(installerDir, LocalInstallerProvisioner.InstallerExeName), "");

        var urls = new Mock<IRemoteUrlService>();
        urls.SetupGet(u => u.Urls).Returns(new RemoteUrlsData { EchokrauTtsVersion = "0.0.2.0", InstallerVersion = "1.3.3.0" });
        var client = new Mock<IClientState>();
        client.SetupGet(c => c.ClientLanguage).Returns(ClientLanguage.German);
        var catalog = new Mock<ITtsEngineCatalogService>();
        catalog.SetupGet(c => c.Engines).Returns(new List<TtsEngineInfo>());
        var log = new Mock<ILogService>();
        var process = new FakeWrapperProcess();
        var service = new EchokrauTtsInstanceService(log.Object, config, urls.Object, client.Object,
            new Mock<IVoicePackService>().Object, catalog.Object, isWindows: true,
            startProcess: _ => process, shutdownClient: new HttpClient(new OkHandler()));
        process.DuringFirstWait = () => service.StopInstance(new EKEventId(0, TextSource.Backend));
        return (service, process, log);
    }

    [Fact]
    public async Task StopWhileWaitingForReady_EndsQuietly_WithoutAFailedStatus()
    {
        var (service, process, log) = StopDuringStartService(new Configuration());

        service.StartInstance();
        await service.LastRun!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(string.Empty, service.CurrentInstallStatus);
        Assert.Equal(string.Empty, service.LaunchFailure);
        Assert.False(service.InstanceStarting);
        Assert.False(service.InstanceRunning);
        Assert.True(process.Disposed);
        log.Verify(l => l.Error(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<EchoEventId>()), Times.Never);
    }

    [Fact]
    public async Task StopWhileCustomDataRestartWaitsForReady_EndsWithoutAnError()
    {
        var config = new Configuration { EchokrauTts = { AutoStartLocalInstance = true, CustomVoicesUrl = "https://example.org/voices.zip" } };
        var (service, process, log) = StopDuringStartService(config);

        service.InstallCustomData(new EKEventId(0, TextSource.Backend));
        await service.LastRun!.WaitAsync(TimeSpan.FromSeconds(30));

        // An interrupted custom-data install did not complete; that is the status, not an exception text.
        Assert.Equal(EchokrauTtsInstanceService.ExitStatus(WrapperLaunchMode.Install, null, stoppedOnPurpose: true),
            service.CurrentInstallStatus);
        Assert.Equal(string.Empty, service.LaunchFailure);
        Assert.False(service.Installing);
        Assert.False(service.InstanceStarting);
        Assert.True(process.Disposed);
        log.Verify(l => l.Error(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<EchoEventId>()), Times.Never);
    }

    // --- A launch that reaches ready: start arguments, OmniVoice steps, the /health probe ---

    /// <summary>A wrapper that is ready at once and runs until killed.</summary>
    private sealed class RunningProcess : IWrapperProcess
    {
        public int Id { get; init; } = 4242;
        private readonly ManualResetEventSlim _exited = new();
        public bool HasExited => _exited.IsSet;
        public bool WaitForExit(int milliseconds) => _exited.Wait(milliseconds);
        public void WaitForExit() => _exited.Wait();
        public void Kill() => _exited.Set();
        public void Dispose() { }
    }

    /// <summary>Answers /health per attempt (1-based); /shutdown and everything else get 200.</summary>
    private sealed class HealthHandler(Func<int, HttpResponseMessage> answer) : HttpMessageHandler
    {
        private int _healthCalls;
        public readonly List<string> HealthUrls = [];
        public Action? DuringFirstHealthCall;

        public int HealthCalls => Volatile.Read(ref _healthCalls);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/health", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            lock (HealthUrls) HealthUrls.Add(request.RequestUri.ToString());
            var call = Interlocked.Increment(ref _healthCalls);
            if (call == 1) DuringFirstHealthCall?.Invoke();
            return Task.FromResult(answer(call));
        }
    }

    private static HttpResponseMessage Health(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private const string HealthWith32 = "{\"status\":\"ok\",\"backend\":\"omnivoice\",\"omnivoice_steps\":32}";

    private sealed class ReadyHarness : IDisposable
    {
        public readonly Configuration Config;
        public readonly RemoteUrlsData Urls;
        public readonly Mock<ILogService> Log = new();
        public readonly FakeTimeProvider Time = new();
        public readonly HealthHandler Handler;
        public readonly EchokrauTtsInstanceService Service;
        public readonly List<List<string>> Starts = [];
        public readonly List<RunningProcess> Processes = [];
        private readonly SemaphoreSlim _ready = new(0);
        private readonly SemaphoreSlim _started = new(0);

        public ReadyHarness(Func<int, HttpResponseMessage>? health = null, string installer = "ELI-1.3.4.0",
            Action<Configuration>? configure = null)
        {
            Config = new Configuration
            {
                // No dashes: the install path validation refuses them.
                TtsInstallRoot = Path.Join(Path.GetTempPath(), "ek_ready_" + Guid.NewGuid().ToString("N")),
                InstalledInstallerVersion = installer,
            };
            configure?.Invoke(Config);
            var installerDir = Path.Join(Config.TtsInstallRoot, LocalInstallerProvisioner.InstallerFolderName);
            Directory.CreateDirectory(installerDir);
            File.WriteAllText(Path.Join(installerDir, LocalInstallerProvisioner.InstallerExeName), "");
            var readyFile = Path.Join(installerDir, "Ready.EchokrauTTS.txt");

            Urls = new RemoteUrlsData { EchokrauTtsVersion = "0.0.3.0", InstallerVersion = installer };
            var urls = new Mock<IRemoteUrlService>();
            urls.SetupGet(u => u.Urls).Returns(Urls);
            var client = new Mock<IClientState>();
            client.SetupGet(c => c.ClientLanguage).Returns(ClientLanguage.German);
            var catalog = new Mock<ITtsEngineCatalogService>();
            catalog.SetupGet(c => c.Engines).Returns(new List<TtsEngineInfo>());
            Handler = new HealthHandler(health ?? (_ => Health("{\"status\":\"ok\"}")));

            Service = new EchokrauTtsInstanceService(Log.Object, Config, urls.Object, client.Object,
                new Mock<IVoicePackService>().Object, catalog.Object, isWindows: true,
                startProcess: info =>
                {
                    var process = new RunningProcess();
                    lock (Starts)
                    {
                        Starts.Add([.. info.ArgumentList]);
                        Processes.Add(process);
                    }
                    File.WriteAllText(readyFile, "");
                    _started.Release();
                    return process;
                },
                shutdownClient: new HttpClient(new OkHandler()), healthClient: new HttpClient(Handler), timeProvider: Time);
            Service.OnInstanceReady += () => _ready.Release();
        }

        /// <summary>Waits until the next launch is ready and its /health probe is done.</summary>
        public async Task WaitReadyAndProbed()
        {
            Assert.True(await _ready.WaitAsync(TimeSpan.FromSeconds(30)), "the wrapper never became ready");
            await FinishProbe();
        }

        public async Task WaitStarted(int count)
        {
            for (var i = 0; i < count; i++)
                Assert.True(await _started.WaitAsync(TimeSpan.FromSeconds(30)), "no wrapper start");
        }

        /// <summary>Lets the probe run to its end: the fake clock moves on until no retry waits any more.</summary>
        public async Task FinishProbe()
        {
            var probe = Service.LastHealthProbe;
            for (var i = 0; i < 3000 && !probe.IsCompleted; i++)
            {
                Time.Advance(TimeSpan.FromSeconds(1));
                await Task.WhenAny(probe, Task.Delay(10));
            }
            Assert.True(probe.IsCompleted, "the health probe never finished");
            await probe;
        }

        public void Dispose()
        {
            Service.StopInstance(new EKEventId(0, TextSource.Backend));
            Service.LastRun?.Wait(TimeSpan.FromSeconds(30));
            try { Directory.Delete(Config.TtsInstallRoot, recursive: true); } catch (IOException) { /* temp dir */ }
        }
    }

    [Fact]
    public async Task ServeArguments_CarryTheOmniVoiceSteps_AsTheLastSlot13()
    {
        using var h = new ReadyHarness(configure: c => c.EchokrauTts.OmniVoiceSteps = 32);

        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        var args = Assert.Single(h.Starts);
        Assert.Equal("echokrautts", args[0]);
        Assert.Equal(14, args.Count);
        Assert.Equal("32", args[13]);
        Assert.Equal(h.Config.EchokrauTts.ResponseCacheMinutesArg, args[12]);
    }

    [Fact]
    public async Task ServeArguments_StrayStoredSteps_PassTheDefault()
    {
        using var h = new ReadyHarness(configure: c => c.EchokrauTts.OmniVoiceSteps = 12);

        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        Assert.Equal("16", Assert.Single(h.Starts)[13]);
    }

    [Fact]
    public async Task CustomDataArguments_CarryTheOmniVoiceSteps_AsTheLastSlot15()
    {
        using var h = new ReadyHarness(configure: c =>
        {
            c.EchokrauTts.OmniVoiceSteps = 8;
            c.EchokrauTts.AutoStartLocalInstance = true;
            c.EchokrauTts.CustomVoicesUrl = "https://example.org/voices.zip";
        });

        h.Service.InstallCustomData(new EKEventId(0, TextSource.Backend));
        await h.WaitReadyAndProbed();

        var args = Assert.Single(h.Starts);
        Assert.Equal("installcustomdataek", args[0]);
        Assert.Equal(16, args.Count);
        Assert.Equal("8", args[15]);
    }

    [Fact]
    public async Task SetOmniVoiceSteps_RunningWithANewInstaller_PersistsAndRestartsWithTheValue()
    {
        using var h = new ReadyHarness();
        h.Service.StartInstance();
        await h.WaitReadyAndProbed();
        await h.WaitStarted(1);

        h.Service.SetOmniVoiceSteps(8);
        await h.WaitStarted(1);

        Assert.Equal(8, h.Config.EchokrauTts.OmniVoiceSteps);
        Assert.Equal(2, h.Starts.Count);
        Assert.Equal("16", h.Starts[0][13]);
        Assert.Equal("8", h.Starts[1][13]);
        Assert.True(h.Processes[0].HasExited);
    }

    [Fact]
    public async Task SetOmniVoiceSteps_OldInstalledAndRemoteInstaller_PersistsWithoutARestart()
    {
        using var h = new ReadyHarness(installer: "ELI-1.3.3.0");
        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        h.Service.SetOmniVoiceSteps(8);

        Assert.Equal(8, h.Config.EchokrauTts.OmniVoiceSteps);
        Assert.Single(h.Starts);
        Assert.False(h.Processes[0].HasExited);
        Assert.True(h.Service.InstanceRunning);
    }

    [Fact]
    public async Task SetOmniVoiceSteps_OldInstalledButNewRemoteInstaller_Restarts_AndTheRestartFetchesIt()
    {
        using var h = new ReadyHarness(installer: "ELI-1.3.3.0");
        h.Service.StartInstance();
        await h.WaitReadyAndProbed();
        var firstRun = h.Service.LastRun!;
        // RemoteUrls.json moved on after the start; no installer URL, so the restart's fetch fails offline.
        h.Urls.InstallerVersion = "ELI-1.3.4.0";

        h.Service.SetOmniVoiceSteps(32);
        await h.Service.LastRun!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(32, h.Config.EchokrauTts.OmniVoiceSteps);
        Assert.NotSame(firstRun, h.Service.LastRun);
        Assert.True(h.Processes[0].HasExited);
        h.Log.Verify(l => l.Info(nameof(LocalInstallerProvisioner.Ensure), "Downloading local installer (ELI-1.3.4.0)",
            It.IsAny<EchoEventId>()), Times.Once);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(0)]
    [InlineData(64)]
    public async Task SetOmniVoiceSteps_ValueNotOffered_IsIgnored(int steps)
    {
        using var h = new ReadyHarness();
        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        h.Service.SetOmniVoiceSteps(steps);

        Assert.Equal(16, h.Config.EchokrauTts.OmniVoiceSteps);
        Assert.Single(h.Starts);
        Assert.False(h.Processes[0].HasExited);
    }

    [Fact]
    public async Task SetOmniVoiceSteps_Unchanged_DoesNotRestart()
    {
        using var h = new ReadyHarness(configure: c => c.EchokrauTts.OmniVoiceSteps = 32);
        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        h.Service.SetOmniVoiceSteps(32);

        Assert.Equal(32, h.Config.EchokrauTts.OmniVoiceSteps);
        Assert.Single(h.Starts);
        Assert.False(h.Processes[0].HasExited);
    }

    [Fact]
    public async Task SetOmniVoiceSteps_StrayStoredValue_IsNormalized_WithoutARestart()
    {
        // 12 already ran as 16, so storing 16 changes nothing the wrapper sees.
        using var h = new ReadyHarness(configure: c => c.EchokrauTts.OmniVoiceSteps = 12);
        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        h.Service.SetOmniVoiceSteps(16);

        Assert.Equal(16, h.Config.EchokrauTts.OmniVoiceSteps);
        Assert.Single(h.Starts);
        Assert.False(h.Processes[0].HasExited);
    }

    [Fact]
    public async Task HealthProbe_ReadsTheStepsFromTheLocalPort_NotFromBaseUrl()
    {
        using var h = new ReadyHarness(_ => Health(HealthWith32), configure: c => c.EchokrauTts.BaseUrl = "http://localhost:9123");

        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        Assert.Equal(32, h.Service.ActiveOmniVoiceSteps);
        Assert.Equal(["http://127.0.0.1:9123/health"], h.Handler.HealthUrls);
    }

    [Fact]
    public async Task HealthProbe_FieldMissing_IsNull()
    {
        using var h = new ReadyHarness(_ => Health("{\"status\":\"ok\",\"backend\":\"xtts\"}"));

        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        Assert.Null(h.Service.ActiveOmniVoiceSteps);
        Assert.Equal(1, h.Handler.HealthCalls);
    }

    [Fact]
    public async Task HealthProbe_FirstAttemptRefused_RetriesAndReadsTheValue()
    {
        using var h = new ReadyHarness(call => call == 1
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : Health(HealthWith32));

        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        Assert.Equal(32, h.Service.ActiveOmniVoiceSteps);
        Assert.Equal(2, h.Handler.HealthCalls);
        h.Log.Verify(l => l.Warning(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<EchoEventId>()), Times.Never);
    }

    [Fact]
    public async Task HealthProbe_ThreeFailures_IsNull_AndWarns()
    {
        using var h = new ReadyHarness(call => call == 2
            ? throw new HttpRequestException("connection refused")
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));

        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        Assert.Null(h.Service.ActiveOmniVoiceSteps);
        Assert.Equal(3, h.Handler.HealthCalls);
        h.Log.Verify(l => l.Warning(It.IsAny<string>(), It.Is<string>(m => m.Contains("500")), It.IsAny<EchoEventId>()), Times.Once);
    }

    [Fact]
    public async Task HealthProbe_OvertakenByAStop_StaysNull()
    {
        using var h = new ReadyHarness(_ => Health(HealthWith32));
        h.Handler.DuringFirstHealthCall = () => h.Service.StopInstance(new EKEventId(0, TextSource.Backend));

        h.Service.StartInstance();
        await h.WaitReadyAndProbed();

        Assert.Equal(1, h.Handler.HealthCalls);
        Assert.Null(h.Service.ActiveOmniVoiceSteps);
        Assert.False(h.Service.InstanceRunning);
    }

    [Fact]
    public async Task StopInstance_ClearsTheActiveSteps()
    {
        using var h = new ReadyHarness(_ => Health(HealthWith32));
        h.Service.StartInstance();
        await h.WaitReadyAndProbed();
        Assert.Equal(32, h.Service.ActiveOmniVoiceSteps);

        h.Service.StopInstance(new EKEventId(0, TextSource.Backend));

        Assert.Null(h.Service.ActiveOmniVoiceSteps);
    }
}
