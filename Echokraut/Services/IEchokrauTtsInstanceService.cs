using System.Collections.Generic;
using Echokraut.DataClasses;
using Echokraut.Enums;
using System;
using System.Threading.Tasks;

namespace Echokraut.Services;

/// <summary>
/// Manages the local EchokrauTTS (F5-TTS wrapper) process lifecycle: install (download wrapper +
/// run its bootstrap via the shared EchokrautLocalInstaller), start, stop. Mirrors
/// <see cref="IAlltalkInstanceService"/> so the UI builder stays symmetric. Fires
/// <see cref="OnInstanceReady"/> when the server is up so BackendService can connect.
/// </summary>
public interface IEchokrauTtsInstanceService
{
    event Action? OnInstanceReady;

    bool Installing { get; }
    bool InstanceRunning { get; }
    bool InstanceStarting { get; }
    bool InstanceStopping { get; }

    /// <summary>Human-readable label for the current install phase (UI progress bar).</summary>
    string CurrentInstallStatus { get; }

    /// <summary>Why the last launch ended before the wrapper was ready, or why it was refused (no download
    /// URL, engine without a model for the game language), in the game language; empty otherwise. Cleared
    /// when a launch begins and on a deliberate stop. Shown on the Backend tab, which otherwise only saw
    /// "Starting..." fall back to "Start". The E2E wait judges a failure by it, never by the status text,
    /// which is localized.</summary>
    string LaunchFailure { get; }

    /// <summary>Coarse 0..1 install progress estimate.</summary>
    float CurrentInstallProgress { get; }

    /// <summary>
    /// Newest wrapper release tag known right now: the shipped baseline from <c>RemoteUrls.json</c>
    /// (<c>echokrauTtsVersion</c>) until <see cref="CheckForWrapperUpdateAsync"/> replaces it with
    /// what GitHub reports. Surfaced here rather than injecting <c>IRemoteUrlService</c> into the
    /// UI: this service owns the wrapper's lifecycle and already holds the URL config.
    /// </summary>
    string LatestWrapperVersion { get; }

    /// <summary>Where the wrapper button stands: not checked yet, checking, update available, up to
    /// date, or the check failed. Drives the button's label and whether it can be clicked.</summary>
    WrapperUpdateState UpdateState { get; }

    /// <summary>Why the last check failed (empty unless <see cref="UpdateState"/> is
    /// <see cref="WrapperUpdateState.CheckFailed"/>) — shown next to the button.</summary>
    string UpdateCheckError { get; }

    /// <summary>
    /// Ask GitHub for the wrapper's latest release and remember both its tag and its zip URL.
    /// <para>Runs ONLY on explicit user request. Unauthenticated GitHub API calls are limited to 60
    /// per hour per user IP, and this plugin already fetches several files from GitHub at startup —
    /// so this must never be put on a timer or into the startup path.</para>
    /// </summary>
    Task CheckForWrapperUpdateAsync();

    /// <summary>
    /// E2E only (request <c>wrapperVersion</c>, plan › B8): makes the next <see cref="Install"/> fetch the published
    /// release <paramref name="tag"/> instead of the <c>RemoteUrls.json</c> baseline, and record that tag — the old half
    /// of a mixed state. One GitHub request (<c>releases/tags/&lt;tag&gt;</c>). Null on success, else why not; the
    /// update state is left alone, so a later <see cref="CheckForWrapperUpdateAsync"/> still finds the newest release.
    /// </summary>
    Task<string?> SelectWrapperReleaseAsync(string tag);

    void Install();
    void StartInstance();
    void StopInstance(EKEventId eventId);

    /// <summary>
    /// Update ONLY the wrapper code to the release behind <c>RemoteUrlsData.EchokrauTtsUrl</c>,
    /// keeping the expensive user data: the installer's <c>updateechokrautts</c> mode extracts the
    /// zip over <c>echokrautts\</c> but skips every entry under <c>samples\</c> and <c>models\</c>,
    /// so voices and downloaded models are neither deleted nor re-downloaded. The wrapper is
    /// (re)started afterwards, exactly like <see cref="Install"/> — install and serve are one
    /// process for this engine. On success <c>EchokrauTtsData.InstalledWrapperVersion</c> is set to
    /// the remote tag. Runs off the UI thread; progress surfaces via
    /// <see cref="CurrentInstallStatus"/> / <see cref="CurrentInstallProgress"/>.
    /// </summary>
    void UpdateWrapper();

    /// <summary>
    /// Developer-only: whether the test-install button may be shown, i.e. a locally built wrapper zip
    /// lies at <see cref="TestWrapperZipPath"/> — derived from a dev load's DLL path, so this is false
    /// on every installed copy of the plugin. Asked per frame by the UI and therefore cached
    /// behind a short re-probe interval; see <see cref="InstallTestWrapper"/> for why this exists.
    /// </summary>
    bool TestInstallAvailable { get; }

    /// <summary>
    /// Where the test install looks for its zip (<c>TestWrapperInstall.ZipPathFor</c>: the wrapper
    /// checkout next to the dev plugin's checkout), or null when the plugin is no dev load.
    /// </summary>
    string? TestWrapperZipPath { get; }

    /// <summary>
    /// Developer-only: install the wrapper from that local zip instead of a published release, then
    /// behave exactly like <see cref="Install"/> (wholesale unpack, voice pack seeded, marked
    /// installed). Exists because the real install path is otherwise untestable before a release:
    /// the download URL is read from <c>RemoteUrls.json</c> on the plugin's <c>main</c> branch, which
    /// overrides the embedded copy, and the update check uses GitHub's <c>/releases/latest</c>, which
    /// ignores drafts and pre-releases. Records <c>TestWrapperInstall.VersionMarker</c> as the
    /// installed tag rather than pretending to be a release. Runs off the UI thread.
    /// </summary>
    void InstallTestWrapper();

    /// <summary>
    /// Install ONLY the user-supplied custom data (a model zip into
    /// <c>echokrautts/models/echokraut_custom</c> and/or a voice-samples zip into
    /// <c>echokrautts/samples</c>), without a full reinstall.
    /// Runs off the UI thread. When a local
    /// instance is running (or <paramref name="installProcess"/> is false and auto-start is on) the
    /// wrapper is restarted afterwards so it reloads with the custom model.
    /// </summary>
    void InstallCustomData(EKEventId eventId, bool installProcess = false);

    /// <summary>
    /// Sub-engines the wrapper knows about, as published by the wrapper repo — the source the engine
    /// dropdown is built from. Exposed here (rather than injecting the catalog service into every
    /// window) because the same service owns the installed wrapper version this list is judged
    /// against. Never empty: it falls back to the list embedded in the plugin.
    /// </summary>
    IReadOnlyList<TtsEngineInfo> AvailableEngines { get; }

    /// <summary>The wrapper's <c>--language</c> for this client (<c>de</c>/<c>en</c>/<c>fr</c>/<c>ja</c>):
    /// what the engine dropdown and the start guard judge <see cref="TtsEngineInfo.Languages"/> against.</summary>
    string ClientLanguageCode { get; }

    /// <summary>
    /// E2E only (part <c>options:pocket-language</c>): while set, <see cref="ClientLanguageCode"/> returns
    /// <paramref name="code"/> instead of the client's language, so the start guard and the wrapper's
    /// <c>--language</c> follow it; null restores the client language. In memory only, a reload clears it.
    /// </summary>
    void SetClientLanguageOverride(string? code);

    /// <summary>True when the configured engine has no model for <see cref="ClientLanguageCode"/>:
    /// starting it would only end in the wrapper's refusal, so Start/Install do nothing and the Start
    /// button is greyed out.</summary>
    bool ConfiguredEngineBlockedByLanguage { get; }

    /// <summary>
    /// Change the local sub-engine by its wrapper id (<c>xtts</c>/<c>f5</c>/<c>moss</c>/…). Persists
    /// the choice; if a local instance is currently running or starting, restarts it so the wrapper
    /// reloads with the new <c>--tts-backend</c>. Since wrapper 0.0.2.0 the bootstrap installs only
    /// the ACTIVE engine, so the restart after a switch to a not-yet-used engine downloads it first
    /// (Qwen: ~6 GB packages + 2-5 GB weights; progress arrives as usual). No-op when the engine is
    /// unchanged or the id is blank.
    /// </summary>
    void SwitchTtsBackend(string engineId);

    /// <summary>
    /// Toggle XTTS fp16 (half-precision) on the local wrapper. Persists the choice; restarts a
    /// running/starting local instance so the model reloads with the new precision. No-op when
    /// unchanged. Only has an effect with the XTTS engine on a CUDA/ROCm GPU.
    /// </summary>
    void SetXttsFp16(bool enabled);

    /// <summary>
    /// Qwen option: sampling temperature (<c>--qwen-temperature</c>), 0.9 = wrapper default, 0.7 =
    /// calmer delivery. Persists; restarts a running/starting local instance. No-op when unchanged.
    /// </summary>
    void SetQwenTemperature(double temperature);

    /// <summary>
    /// Wrapper response cache on/off (<c>--response-cache-minutes 0</c> when off; on leaves the
    /// wrapper's <c>config.json</c> in charge). Persists; restarts a running/starting local instance.
    /// No-op when unchanged.
    /// </summary>
    void SetResponseCache(bool enabled);

    /// <summary>
    /// Pocket option: sampler decoding steps for the ACTIVE model size (1/4/8, 1 only on 24 layers,
    /// <c>--pocket-decode-steps</c>). Persists;
    /// restarts a running/starting local instance. No-op when unchanged.
    /// </summary>
    void SetPocketDecodeSteps(int steps);

    /// <summary>
    /// Pocket option: model size (24 or 6 layers, <c>--pocket-layers</c>). Each size keeps its own
    /// decoding steps; the 6-layer model never runs with 1. Persists; restarts a running/starting
    /// local instance. No-op when unchanged or unknown.
    /// </summary>
    void SetPocketLayers(int layers);

    /// <summary>
    /// OmniVoice option: diffusion steps (8 / 16 / 32, <c>--omnivoice-steps</c>). Ignores any other value.
    /// Persists a changed value; restarts a running/starting local instance only when the effective value
    /// changed and the installed or the remote installer forwards it (ELI-1.3.4.0 or newer), otherwise
    /// the value only takes effect with a later installer.
    /// </summary>
    void SetOmniVoiceSteps(int steps);

    /// <summary>
    /// Diffusion steps the running local wrapper reports on <c>/health</c> (<c>omnivoice_steps</c>), read
    /// once after it became ready. Null while not running, for another engine, or when the probe failed.
    /// </summary>
    int? ActiveOmniVoiceSteps { get; }
}
