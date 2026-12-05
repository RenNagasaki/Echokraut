using Echotools.Logging.Services;
using System.Numerics;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echotools.Logging.DataClasses;
using Echokraut.Enums;
using Echotools.Logging.Enums;


namespace Echokraut.Services;
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ManagedBass;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

public sealed class Live3DAudioEngine : IDisposable
{
    private readonly ILogService _log;

    public event Action<Guid>? SourceEnded;

    readonly int _deviceIndex;
    bool _inited;
    volatile bool _disposed;

    float _distanceFactor = 1f;
    float _dopplerFactor = 1f;
    internal float DistanceFactor => _distanceFactor;
    internal float DopplerFactor => _dopplerFactor;

    readonly ConcurrentDictionary<Guid, Source> _sources = new();

    // Listener-Update
    Timer? _listenerTimer;
    int _listenerIntervalMs = 8; // ~125 Hz
    Vector3D _listenerFront = new(0, 0, 1);
    Vector3D _listenerTop   = new(0, 1, 0);
    Vector3D _listenerPosSmoothed = null!;
    Vector3D _listenerPosLast = null!;
    long _listenerLastTicks;
    const float _listenerSmoothHz = 30f;

    // Cached game-state written from the framework thread, read by ListenerTick (timer thread)
    volatile float _fwPosX, _fwPosY, _fwPosZ;
    volatile float _fwFrX = 0, _fwFrY = 0, _fwFrZ = 1;
    volatile float _fwToX = 0, _fwToY = 1, _fwToZ = 0;
    volatile bool _fwStateReady;

    public Live3DAudioEngine(ILogService log, int deviceIndex = -1)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _deviceIndex = deviceIndex;
    }

    public void ConfigureListener(Vector3D position, Vector3D front, Vector3D top,
                                  float distanceFactor = 1f, float rolloffFactor = 1f, float dopplerFactor = 1f)
    {
        EnsureInit();
        _distanceFactor = distanceFactor;
        _dopplerFactor = dopplerFactor;

        NormalizeOrthonormalize(ref front, ref top); 
        _listenerFront = front;
        _listenerTop   = top;
        _listenerPosSmoothed = position;
        _listenerPosLast     = position;
        _listenerLastTicks   = Stopwatch.GetTimestamp();

        Bass.Set3DPosition(position, new Vector3D(), front, top);
        Bass.Set3DFactors(distanceFactor, rolloffFactor, 0f); 
        Bass.Apply3D();
 
        _listenerTimer?.Dispose();
        _listenerTimer = new Timer(_ => ListenerTick(), null, 0, _listenerIntervalMs);
    }

    public void SetListenerPollInterval(int intervalMs) 
    {
        _listenerIntervalMs = Math.Max(4, intervalMs);
        if (_listenerTimer != null) _listenerTimer.Change(0, _listenerIntervalMs);
    }

    static void NormalizeOrthonormalize(ref Vector3D front, ref Vector3D top) 
    {
        front = Normalize(front);
        var right = Normalize(Cross(front, top));
        // right ⊥ front, both unit vectors → cross product is already unit length
        top = Cross(right, front);

        static Vector3D Normalize(Vector3D v) {
            var len = MathF.Sqrt(v.X*v.X + v.Y*v.Y + v.Z*v.Z);
            return len > 1e-6f ? new Vector3D(v.X/len, v.Y/len, v.Z/len) : new Vector3D(0,1,0);
        }
        static Vector3D Cross(Vector3D a, Vector3D b)
            => new Vector3D(a.Y*b.Z - a.Z*b.Y, a.Z*b.X - a.X*b.Z, a.X*b.Y - a.Y*b.X);
    }

    // Threshold for skipping listener orientation update when camera hasn't moved enough
    const float FrontChangeCosThreshold = 0.99995f;
    // Minimum squared velocity (units/s) below which we treat listener as stationary
    const float MinVelocitySqThreshold = 0.0001f;

    /// <summary>
    /// Called from the framework thread (safe to access game objects).
    /// Reads the local player's world position and the camera orientation matrix,
    /// then caches them in volatile fields for use by the timer-thread ListenerTick.
    /// </summary>
    public unsafe void UpdateFromGameState(System.Numerics.Vector3 playerPos,
                                           float frX, float frY, float frZ,
                                           float toX, float toY, float toZ)
    {
        if (_disposed) return;
        _fwPosX = playerPos.X; _fwPosY = playerPos.Y; _fwPosZ = playerPos.Z;
        _fwFrX = frX; _fwFrY = frY; _fwFrZ = frZ;
        _fwToX = toX; _fwToY = toY; _fwToZ = toZ;
        _fwStateReady = true;
    }

    void ListenerTick()
    {
        if (_disposed || !_inited || !_fwStateReady) return;

        // Read cached values written from the framework thread — no game-object access here
        var front = new Vector3D(_fwFrX, _fwFrY, _fwFrZ);
        var top   = new Vector3D(_fwToX, _fwToY, _fwToZ);

        static float Dot(Vector3D a, Vector3D b) => a.X*b.X + a.Y*b.Y + a.Z*b.Z;
        static Vector3D Norm(Vector3D v)
        {
            var l = MathF.Sqrt(v.X*v.X + v.Y*v.Y + v.Z*v.Z);
            return l > 1e-6f ? new(v.X/l, v.Y/l, v.Z/l) : new(0, 0, 1);
        }

        var newFront = Norm(front);
        var oldFront = Norm(_listenerFront);
        float cos = Math.Clamp(Dot(newFront, oldFront), -1f, 1f);

        if (cos > FrontChangeCosThreshold)
        {
            front = _listenerFront;
            top   = _listenerTop;
        }
        else
        {
            NormalizeOrthonormalize(ref front, ref top);
            _listenerFront = front;
            _listenerTop   = top;
        }

        var target = new Vector3D(_fwPosX, _fwPosY, _fwPosZ);
        var now = Stopwatch.GetTimestamp();
        var dt = Math.Max(1e-4f, (float)(now - _listenerLastTicks) / Stopwatch.Frequency);

        float alpha = 1f - MathF.Exp(-dt * _listenerSmoothHz);
        _listenerPosSmoothed = Lerp(_listenerPosSmoothed, target, alpha);

        var velUnitsPerSec = Scale(Sub(_listenerPosSmoothed, _listenerPosLast), 1f / dt);
        var velMetersPerSec = Scale(velUnitsPerSec, 1f / _distanceFactor);

        float v2 = velMetersPerSec.X * velMetersPerSec.X + velMetersPerSec.Y * velMetersPerSec.Y +
                   velMetersPerSec.Z * velMetersPerSec.Z;
        if (v2 < MinVelocitySqThreshold) velMetersPerSec = new Vector3D();

        _listenerPosLast = _listenerPosSmoothed;
        _listenerLastTicks = now;

        Bass.Set3DPosition(_listenerPosSmoothed, velMetersPerSec, _listenerFront, _listenerTop);
        Bass.Apply3D();

        static Vector3D Sub(Vector3D a, Vector3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        static Vector3D Scale(Vector3D a, float s) => new(a.X * s, a.Y * s, a.Z * s);
        static Vector3D Lerp(Vector3D a, Vector3D b, float t)
            => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
    }

    public Guid PlayStream(Stream source,
                           int sampleRate = 24000,
                           int channels = 1,
                           bool float32 = false,
                           int bufferMs = 350,
                           int readChunkMs = 20,
                           bool leaveOpen = false,
                           bool autoDetectWavHeader = true,
                           double volume = 1.0,
                           Vector3D? initialPosition = null,
                           Func<Vector3D>? positionProvider = null,
                           int pollIntervalMs = 15,
                           bool use3d = true,
                           Action<Guid>? onStreamCreated = null)
    {
        EnsureInit();
        if (use3d && channels != 1) throw new InvalidOperationException("3D benötigt Mono (1 Kanal).");

        pollIntervalMs = Math.Min(pollIntervalMs, _listenerIntervalMs);

        var id = Guid.NewGuid();
        var src = new Source(this, id, source, sampleRate, channels, float32, bufferMs, readChunkMs,
                             leaveOpen, autoDetectWavHeader, volume, initialPosition ?? new Vector3D(), positionProvider, pollIntervalMs, use3d);
        if (!_sources.TryAdd(id, src))
            throw new InvalidOperationException("ID collision.");

        // Hand the id to the caller BEFORE starting: Start() blocks (WAV header sniff on a slow
        // network stream + prebuffer cushion, seconds on a sub-realtime TTS source). Without this
        // the caller has no id to stop with during that window, so a line the player skipped mid-
        // startup started playing anyway.
        onStreamCreated?.Invoke(id);

        src.Start();
        return id;
    }

    private long _underruns;

    /// <summary>Stream underruns (rebuffer pauses) over all sources since the engine was created; the E2E
    /// telemetry reads the difference around one played line.</summary>
    public long UnderrunCount => Interlocked.Read(ref _underruns);

    public PlaybackState GetState(Guid id) => _sources.TryGetValue(id, out var s) ? s.State : PlaybackState.Stopped;

    /// <summary>True while the voice of this source is being heard: past its leading silence, channel playing.</summary>
    public bool IsAudible(Guid id) => _sources.TryGetValue(id, out var s) && s.IsAudible;
    public void Pause(Guid id) { if (_sources.TryGetValue(id, out var s)) s.Pause(); }
    public void Resume(Guid id) { if (_sources.TryGetValue(id, out var s)) s.Resume(); }
    public void Stop(Guid id) { if (_sources.TryRemove(id, out var s)) s.StopAndDispose(); }
    public void StopAll() { foreach (var id in _sources.Keys.ToArray()) Stop(id); }

    public void SetVolume(Guid id, double volume) { if (_sources.TryGetValue(id, out var s)) s.Volume = volume; }
    public double GetVolume(Guid id) => _sources.TryGetValue(id, out var s) ? s.Volume : 0;

    /// <summary>What BASS itself reports for the channel, not the cached value.</summary>
    public float? ReadChannelVolume(Guid id) => _sources.TryGetValue(id, out var s) ? s.ReadChannelVolume() : null;

    public void SetSourcePosition(Guid id, Vector3D pos) { if (_sources.TryGetValue(id, out var s)) s.Set3DSourcePosition(pos); }
    public void SetSourcePoller(Guid id, Func<Vector3D?> provider, int intervalMs = 8)
    {
        intervalMs = Math.Min(intervalMs, _listenerIntervalMs);
        if (_sources.TryGetValue(id, out var s)) s.Set3DSourcePoller(provider, intervalMs);
    }

    void EnsureInit()
    {
        if (_inited) return;

        // robustere globale Audio-Buffering-Settings
        Bass.Configure(Configuration.UpdatePeriod, 10);        // ms
        Bass.Configure(Configuration.DeviceBufferLength, 120); // ms
        Bass.Configure(Configuration.SRCQuality, 4);           // better SRC
        Bass.Configure(Configuration.FloatDSP, true);          // falls verfügbar im Wrapper
        Bass.Configure(Configuration.Float, true);             // je nach ManagedBass enum

        if (!Bass.Init(_deviceIndex, 48000, DeviceInitFlags.Default | DeviceInitFlags.Device3D) &&
            Bass.LastError != Errors.Already)
            throw new InvalidOperationException($"Bass.Init failed: {Bass.LastError}");

        _inited = true;
    }

    internal void OnSourceEnded(Guid id)
    {
        _sources.TryRemove(id, out _);
        SourceEnded?.Invoke(id);
    }

    public void Dispose()
    {
        // Signal ListenerTick to exit immediately and prevent future ticks from touching game objects
        _disposed = true;

        // Wait for any in-flight ListenerTick callback to finish before we free BASS
        if (_listenerTimer != null)
        {
            using var timerDone = new System.Threading.ManualResetEvent(false);
            _listenerTimer.Dispose(timerDone);
            timerDone.WaitOne(TimeSpan.FromSeconds(1));
            _listenerTimer = null;
        }

        StopAll();
        if (_inited) Bass.Free();
        _inited = false;
    }

    sealed class Source : IDisposable
    {
        readonly Live3DAudioEngine _engine;
        readonly Guid _id;
        readonly Stream _source;
        readonly bool _leaveOpen;
        readonly bool _autoDetectWav;
        readonly int _bufferMs;
        readonly int _readChunkMs;
        readonly object _bassLock = new();

        bool _startupChecked;
        int _startupSkipBytes; 
        int _startupProbeLen;
        readonly byte[] _startupProbe = new byte[12]; 

        int _sr;
        int _ch;
        int _bitsIn;
        bool _isIEEEFloatIn;
        bool _convertToFloat;
        int _bytesPerSampleIn;
        int _bytesPerSampleOut;
        
        int _fadePos;         // 0.._fadeTotalSamples
        int _fadeTotalSamples;

        readonly BlockingCollection<byte[]> _q;
        readonly CancellationTokenSource _cts = new();
        readonly ManualResetEventSlim _playGate = new(true);
        readonly object _stateLock = new();

        int _h;
        Task? _reader, _writer, _rebufferWatchdog;
        volatile int _ended;
        // Cushion the stream (re)starts on. Grows on every underrun until the source's shortfall
        // fits — see StreamBufferPolicy.
        volatile int _cushionMs = StreamBufferPolicy.InitialCushionMs;
        // True while the watchdog (not the user) holds the channel paused for a refill.
        bool _rebuffering;
        // Set once the read loop has drained the whole source (all bytes buffered/queued). Lets the
        // prebuffer start immediately for a fully-arrived clip instead of waiting for a cushion that
        // a short stream will never reach.
        volatile bool _readerDone;
        // Total bytes handed to BASS (output format), counted by us. This — minus the play position
        // — is how much audio is buffered ahead of the playhead.
        //
        // It exists because BASS_ChannelGetData(BASS_DATA_AVAILABLE) reports the PLAYBACK buffer,
        // which BASS only fills from a push stream's queue while the channel is actually playing.
        // Before ChannelPlay it therefore sits at a small constant no matter how much we push, so a
        // prebuffer cushion measured that way can never be reached: playback then waits for the only
        // other release condition, _readerDone — i.e. until the whole clip has been generated. That
        // was the "streaming still waits for the full audio" bug (measured 2026-08-01: bytes arrived
        // progressively at 2.42x real-time from 21.5s on, yet playback started at 24.892s, 4ms after
        // the backend reported done).
        long _pushedOutBytes;
        // True while Start() is running. Start blocks for as long as the header sniff and the
        // prebuffer cushion take, and State is still Stopped during that time — without this flag
        // StopAndDispose would early-out and the source would start playing right after the stop.
        volatile bool _starting;
        volatile int _ctsDisposed;
        SyncProcedure? _endSync;
        volatile float _volume;
        Timer? _pollTimer;
        Func<Vector3D?>? _positionProvider;
        volatile Vector3D _srcPos;
        Vector3D _lastPos = null!;
        long _lastTicks;
        Vector3D _smoothPos = null!;
        const float _smoothHz = 20f;

        
        int _dsp;
        DSPProcedure? _volDsp;
        bool _outIsFloat;

        readonly Queue<byte[]> _prefetchQueue = new();
        bool _headerChecked;

        public PlaybackState State { get; private set; } = PlaybackState.Stopped;

        // Output byte (same count as _pushedOutBytes) of the first sample above the onset threshold; -1 until found.
        long _audibleAtOutByte = -1;

        public bool IsAudible
        {
            get
            {
                long onset = Interlocked.Read(ref _audibleAtOutByte);
                if (onset < 0) return false;
                lock (_bassLock)
                {
                    if (_h == 0 || Bass.ChannelIsActive(_h) != PlaybackState.Playing) return false;
                    return Bass.ChannelGetPosition(_h, PositionFlags.Bytes) >= onset;
                }
            }
        }

        public double Volume
        {
            get { lock (_stateLock) return _volume; }
            set
            {
                var v = (float)Math.Clamp(value, 0.0, 1f);
                lock (_stateLock)
                {
                    _volume = v;
                    if (_h != 0)
                        Bass.ChannelSetAttribute(_h, ChannelAttribute.Volume, _volume);
                }
            }
        }
        
        public float? ReadChannelVolume()
        {
            lock (_stateLock)
                return _h != 0 && Bass.ChannelGetAttribute(_h, ChannelAttribute.Volume, out float value) ? value : null;
        }

        static bool LooksLikeRiffWave12(ReadOnlySpan<byte> b)
        {
            return b.Length >= 12
                   && b.Slice(0, 4).SequenceEqual("RIFF"u8)
                   && b.Slice(8, 4).SequenceEqual("WAVE"u8);
        }

        bool _use3d;

        public Source(Live3DAudioEngine engine, Guid id, Stream source,
                      int sampleRate, int channels, bool float32,
                      int bufferMs, int readChunkMs,
                      bool leaveOpen, bool autoDetectWavHeader,
                      double initialVolume, Vector3D initialPos,
                      Func<Vector3D?>? posProvider, int pollIntervalMs, bool use3d = true)
        {
            _engine = engine;
            _id = id;
            _source = source;
            _sr = sampleRate;
            _ch = channels;
            _bitsIn = float32 ? 32 : 16;
            _isIEEEFloatIn = float32;
            _bufferMs = bufferMs;
            _readChunkMs = readChunkMs;
            _leaveOpen = leaveOpen;
            _autoDetectWav = autoDetectWavHeader;
            _volume = (float)Math.Clamp(initialVolume, 0.0, 1.0);
            _srcPos = initialPos;
            _positionProvider = posProvider;
            _use3d = use3d;
            _q = new BlockingCollection<byte[]>(new ConcurrentQueue<byte[]>(), 256);
            if (posProvider != null)
                _pollTimer = new Timer(_ => PollPosition(), null, pollIntervalMs, pollIntervalMs);
        }

        public void Start()
        {
            _starting = true;
            try
            {
                StartCore();
            }
            catch (Exception ex) when (_cts.IsCancellationRequested)
            {
                // Stopped while starting up: the teardown disposes the source stream and frees the
                // channel under us, so anything thrown here is fallout of a cancellation we asked
                // for, not a playback error.
                _engine._log.Debug(nameof(Start), $"Startup aborted by stop: {ex.Message}",
                                   new EKEventId(0, TextSource.None));
            }
            finally
            {
                _starting = false;
            }
        }

        void StartCore()
        {
            // Splits the gap between "backend handed us the stream" and "audio is audible" into its
            // two very different halves: waiting for the source's FIRST bytes (model warm-up — not a
            // bug) versus everything the engine does afterwards. Both lines carry a wall-clock
            // timestamp in dalamud.log, which is what lines them up against the backend's job log.
            var startup = Stopwatch.StartNew();

            ResolveInputFormat();
            _engine._log.Debug(nameof(StartCore),
                $"Input format resolved after {startup.ElapsedMilliseconds}ms " +
                $"(this is the wait for the source's first bytes); {_sr}Hz {_ch}ch {_bitsIn}bit",
                new EKEventId(0, TextSource.None));

            var outFlags = DeriveOutputFormat();

            // Resolving the format reads from the source stream and can block for seconds on a
            // slow network source. If the line was stopped meanwhile, never open a BASS channel.
            if (_cts.IsCancellationRequested) return;

            CreateAndConfigureChannel(outFlags);

            _reader = Task.Run(ReadLoop, _cts.Token);
            _writer = Task.Run(WriteLoop, _cts.Token);

            _lastPos = _srcPos;
            _smoothPos = _srcPos;
            _lastTicks = Stopwatch.GetTimestamp();
            if (!PrebufferAndStartWithFadeIn()) return;
            // THE number the whole "streaming waits for the whole clip" question turns on: compare
            // this line's wall-clock timestamp against the backend's "tts request done". Earlier =
            // streaming works and the complaint is about time-to-first-audio (model warm-up above);
            // equal = playback really does wait for the full clip.
            _engine._log.Debug(nameof(StartCore),
                $"Playback started {startup.ElapsedMilliseconds}ms after this source began starting up",
                new EKEventId(0, TextSource.None));
            SetState(PlaybackState.Playing);
        }

        /// <summary>
        /// Determines sample rate / channels / bit depth of the incoming data, consuming any WAV
        /// header on the way. Falls back to the raw-PCM defaults (16-bit mono) whenever the source
        /// isn't WAV or the header can't be parsed.
        /// </summary>
        void ResolveInputFormat()
        {
            if (!_autoDetectWav)
            {
                UseRawPcmDefaults();
                return;
            }

            if (_source.CanSeek)
            {
                long p0 = _source.Position;
                Span<byte> head = stackalloc byte[12];
                int n = _source.Read(head);
                _source.Position = p0;

                if (LooksLikeRiffWave12(head[..Math.Max(0, n)]))
                {
                    var ok = TryConsumeAllWavHeadersSeekable(_engine._log, _source, out var fmt);
                    _engine._log.Debug(nameof(Start), $"WAV seek parse ok={ok}, posNow={_source.Position}", new EKEventId(0, TextSource.None));
                    if (ok) ApplyWavFormat(fmt);
                }
                else
                {
                    // Not WAV -> leave stream position untouched, treat as raw PCM defaults
                    UseRawPcmDefaults();
                }
            }
            else
            {
                TrySniffAndStripWavHeaderNonSeek(_source, _prefetchQueue, out var fmt);
                if (fmt != null) ApplyWavFormat(fmt);
                else UseRawPcmDefaults();
            }

            _headerChecked = true;
        }

        void ApplyWavFormat(WavFormat fmt)
        {
            _sr = fmt.SampleRate;
            _ch = fmt.Channels;
            _bitsIn = fmt.BitsPerSample;
            _isIEEEFloatIn = fmt.IsIEEEFloat;
        }

        void UseRawPcmDefaults()
        {
            _isIEEEFloatIn = false;
            _bitsIn = 16;
            _ch = 1;
        }

        /// <summary>
        /// Derives the fade-in length, the sample sizes and the BASS channel flags from the
        /// resolved input format. Returns the flags the channel has to be created with.
        /// </summary>
        BassFlags DeriveOutputFormat()
        {
            const int FadeInMs = 150;
            _fadeTotalSamples = Math.Max(1, _sr * FadeInMs / 1000) * _ch;
            _fadePos = 0;

            if (_use3d && _ch != 1) throw new InvalidOperationException("3D benötigt Mono (1 Kanal).");

            _bytesPerSampleIn = Math.Max(1, _bitsIn / 8);
            _convertToFloat = !_isIEEEFloatIn && _bitsIn != 16;

            var wantsFloat = _isIEEEFloatIn || _convertToFloat;
            _bytesPerSampleOut = wantsFloat ? 4 : 2;

            var flags = wantsFloat ? BassFlags.Float : BassFlags.Default;
            if (_use3d) flags |= BassFlags.Bass3D;

            _engine._log.Debug(nameof(Start),
                           $"FMT DECIDED: sr={_sr} ch={_ch} bits={_bitsIn} ieeeFloat={_isIEEEFloatIn} convertToFloat={_convertToFloat} use3d={_use3d}",
                           new EKEventId(0, TextSource.None));
            return flags;
        }

        /// <summary>Opens the push stream and applies buffer, volume, 3D and the end-sync hook.</summary>
        void CreateAndConfigureChannel(BassFlags outFlags)
        {
            _h = Bass.CreateStream(_sr, _ch, outFlags, StreamProcedureType.Push);
            if (_h == 0)
                throw new InvalidOperationException($"CreateStream failed: {Bass.LastError}");

            if (_use3d)
                Bass.ChannelSet3DAttributes(_h, ManagedBass.Mode3D.Normal, 1f, 1000f, -1, -1, 0);

            // Roomy playback buffer so the prebuffer can bank audio ahead of the device — absorbs
            // jitter from a slower-than-real-time streaming source (EchokrauTTS XTTS) without
            // starving. Must exceed the largest cushion the rebuffer watchdog can grow to
            // (StreamBufferPolicy.MaxCushionMs), otherwise that cushion can never actually fit.
            var channelBufferMs = MathF.Max(_bufferMs, StreamBufferPolicy.MaxCushionMs + 500);
            Bass.ChannelSetAttribute(_h, ChannelAttribute.Buffer, channelBufferMs / 1000f);

            Bass.ChannelSetAttribute(_h, ChannelAttribute.Volume, 1f);
            if (_use3d)
            {
                Bass.ChannelSet3DPosition(_h, _srcPos, null, new Vector3D());
                Bass.Apply3D();
            }
            Bass.ChannelSetAttribute(_h, ChannelAttribute.Volume, _volume);

            _endSync = OnEndSync;
            if (Bass.ChannelSetSync(_h, SyncFlags.End, 0, _endSync) == 0)
                throw new InvalidOperationException($"ChannelSetSync(End) failed: {Bass.LastError}");
        }

        /// <summary>
        /// Fills the prebuffer cushion and starts the channel. Returns false when the source was
        /// stopped before playback could begin — the caller must not mark it as playing then.
        /// </summary>
        bool PrebufferAndStartWithFadeIn()
        {
            if (_cts.IsCancellationRequested) return false;
            if (_h == 0) return false;
            int frameOut = _bytesPerSampleOut * _ch;

            int silenceMs    = 10;
            int silenceBytes = Math.Max(frameOut, _sr * frameOut * silenceMs / 1000);
            PushSilence(silenceBytes);

            // Prebuffer cushion so a source that delivers slower than real-time (e.g. EchokrauTTS
            // XTTS token-streaming on a modest GPU) doesn't immediately starve the BASS push stream.
            // Start as soon as EITHER the cushion is reached OR the whole clip has already arrived
            // (_readerDone) — the latter keeps short lines low-latency AND fully buffered (clean).
            // Fast sources (AllTalk, local files) fill the cushion almost instantly, so their
            // first-audio latency barely changes. See StreamBufferPolicy for the rules; a source
            // that keeps starving grows the cushion via the rebuffer watchdog below.
            WaitForCushion(frameOut, _cushionMs, StreamBufferPolicy.PrebufferTimeoutMs);

            // Waiting for the cushion can take seconds on a sub-realtime source. A stop that
            // arrived meanwhile (player skipped the line, dialog closed) must win — otherwise the
            // skipped line starts playing here, long after it was cancelled.
            lock (_stateLock)
            {
                if (_cts.IsCancellationRequested || _h == 0) return false;

                if (!Bass.ChannelPlay(_h, false))
                    throw new InvalidOperationException($"ChannelPlay failed: {Bass.LastError}");

                _rebufferWatchdog = Task.Run(RebufferLoop, _cts.Token);
            }

            return true;
        }

        /// <summary>
        /// Blocks until the buffered audio reaches <paramref name="cushionMs"/>, the source is
        /// fully read, the timeout expires, or playback is torn down.
        ///
        /// <para>Logs how long it actually waited whenever that is long enough to be noticeable.
        /// This is the number to look at when playback "feels like it waits for the whole clip":
        /// it separates "the cushion is simply large relative to this source's throughput" from
        /// "the source keeps starving and the watchdog grew the cushion" — those need different
        /// fixes, and the difference is not visible in the code.</para>
        /// </summary>
        void WaitForCushion(int frameOut, int cushionMs, int timeoutMs)
        {
            int targetByte = StreamBufferPolicy.BytesForMs(cushionMs, _sr, frameOut);
            var sw = Stopwatch.StartNew();
            var bytesPerSecond = Math.Max(1, _sr * frameOut);

            // What was already buffered when this wait started. A mid-clip refill begins with a
            // partly filled buffer, and crediting that to the source would read as fast delivery.
            var bufferedAtStart = BufferedOutBytes();

            // Once the source is measured as too slow to stream, the cushion stops being the release
            // condition: the only sensible outcomes are "the whole clip arrived" or the long timeout.
            // See StreamBufferPolicy.ShouldWaitForFullClip — a cushion cannot beat a source that
            // produces slower than playback consumes, it only decides where the glitches land.
            var waitingForFullClip = false;
            var effectiveTimeout = timeoutMs;

            while (!_cts.IsCancellationRequested && _h != 0)
            {
                // Our own counter, NOT BASS_DATA_AVAILABLE: the latter reports the playback buffer,
                // which a push stream only fills once it plays — so before the first ChannelPlay it
                // never reaches the cushion and playback ended up waiting for the whole clip.
                int buffered = BufferedOutBytes();
                var delivered = buffered - bufferedAtStart;

                if (!waitingForFullClip
                    && StreamBufferPolicy.ShouldWaitForFullClip(sw.ElapsedMilliseconds, delivered,
                                                               bytesPerSecond, _readerDone))
                {
                    waitingForFullClip = true;
                    effectiveTimeout = StreamBufferPolicy.FullClipWaitTimeoutMs;
                    var rate = StreamBufferPolicy.DeliveryRate(delivered, sw.ElapsedMilliseconds, bytesPerSecond);
                    _engine._log.Info(nameof(WaitForCushion),
                        $"Source delivers {rate:F2}x real-time (below {StreamBufferPolicy.MinStreamableRate:F2}x) — " +
                        "waiting for the whole clip instead of streaming it, so the line plays in one piece",
                        new EKEventId(0, TextSource.None));
                }

                var releaseTarget = waitingForFullClip ? long.MaxValue : targetByte;
                if (StreamBufferPolicy.ShouldStartPlayback(buffered, releaseTarget, _readerDone,
                                                           sw.ElapsedMilliseconds, effectiveTimeout))
                {
                    LogCushionWait(sw.ElapsedMilliseconds, cushionMs, buffered, targetByte, bytesPerSecond, effectiveTimeout);
                    return;
                }
                Thread.Sleep(5);
            }
        }

        /// <summary>
        /// One line per noticeable prebuffer wait: why it ended, how long it took, and the
        /// delivery rate that implies. Below the threshold it stays silent, so a healthy fast
        /// source (AllTalk, a cached file) logs nothing.
        /// </summary>
        void LogCushionWait(long elapsedMs, int cushionMs, int availableBytes, int targetBytes,
                            int bytesPerSecond, int timeoutMs)
        {
            const int NoticeableWaitMs = 500;
            if (elapsedMs < NoticeableWaitMs) return;

            var reason = _readerDone ? "whole clip arrived"
                       : availableBytes >= targetBytes ? "cushion filled"
                       : elapsedMs >= timeoutMs ? "TIMED OUT — source never delivered enough"
                       : "stopped";

            // Audio buffered per second of waiting, relative to real time. Below 1.0 means the
            // engine produces slower than playback consumes, which is what makes the cushion
            // expensive in the first place.
            var rate = elapsedMs > 0 ? availableBytes / (double)bytesPerSecond / (elapsedMs / 1000.0) : 0;

            // bassAvailable is logged purely for comparison: while the channel has not started, it
            // stays flat no matter how much is pushed — that gap between the two numbers IS the bug
            // this measurement is about. Once playback runs, the two track each other.
            var bassAvailable = _h != 0 ? Bass.ChannelGetData(_h, IntPtr.Zero, (int)DataFlags.Available) : -1;

            _engine._log.Info(nameof(WaitForCushion),
                $"Prebuffer wait {elapsedMs}ms for a {cushionMs}ms cushion ({reason}); " +
                $"buffered {availableBytes}/{targetBytes} bytes ≈ {rate:F2}x real-time delivery " +
                $"(BASS reported {bassAvailable})",
                new EKEventId(0, TextSource.None));
        }

        /// <summary>
        /// Watches the push-stream fill level while the source is still delivering. When it drops
        /// to the low-water mark the clip would otherwise glitch its way through the rest of the
        /// line; instead we pause, grow the cushion, refill, and resume. A user-initiated pause is
        /// left alone — only a stream we paused ourselves gets resumed here.
        /// </summary>
        void RebufferLoop()
        {
            int frameOut = _bytesPerSampleOut * _ch;
            int lowWaterByte = StreamBufferPolicy.BytesForMs(StreamBufferPolicy.LowWaterMs, _sr, frameOut);

            // Backdated past the interval so the FIRST rebuffer is never held back by it.
            long lastRebufferMs = -StreamBufferPolicy.MinRebufferIntervalMs - 1;
            var sinceStart = Stopwatch.StartNew();

            while (!_cts.IsCancellationRequested && _h != 0 && !_readerDone)
            {
                if (State != PlaybackState.Playing) { Thread.Sleep(20); continue; }

                // Our own fill counter, the same one WaitForCushion uses — NOT BASS_DATA_AVAILABLE.
                // That reports the playback buffer, which BASS refills only gradually after a
                // resume, so measuring it here made the watchdog react to its own resume: pause →
                // refill → resume → "underrun" → pause … thousands of iterations per second, each
                // one an Info line ("cushion now 6000ms" repeated in the same millisecond).
                if (!StreamBufferPolicy.ShouldRebuffer(BufferedOutBytes(), lowWaterByte, _readerDone)
                    || !StreamBufferPolicy.MayRebufferAgain(sinceStart.ElapsedMilliseconds - lastRebufferMs))
                {
                    Thread.Sleep(20);
                    continue;
                }

                bool paused;
                lock (_stateLock)
                {
                    // Pause first, count it as a rebuffer only if the pause really happened. Growing
                    // the cushion and logging before this — and `continue`ing without a sleep when
                    // the pause failed — turned a channel that refuses to pause into a hot loop.
                    paused = State == PlaybackState.Playing && _h != 0 && Bass.ChannelPause(_h);
                    if (paused) _rebuffering = true;
                }

                if (!paused) { Thread.Sleep(20); continue; } // user paused/stopped meanwhile

                lastRebufferMs = sinceStart.ElapsedMilliseconds;
                Interlocked.Increment(ref _engine._underruns);
                _cushionMs = StreamBufferPolicy.NextCushionMs(_cushionMs);
                _engine._log.Info(nameof(RebufferLoop),
                    $"Stream underrun — pausing to rebuffer, cushion now {_cushionMs}ms",
                    new EKEventId(0, TextSource.None));

                WaitForCushion(frameOut, _cushionMs, StreamBufferPolicy.PrebufferTimeoutMs);

                lock (_stateLock)
                {
                    // Only resume what WE paused, and only if the user didn't pause/stop since.
                    if (_rebuffering && State == PlaybackState.Playing && _h != 0)
                        Bass.ChannelPlay(_h, false);
                    _rebuffering = false;
                }
            }
        }

        void PushSilence(int bytes)
        {
            if (bytes <= 0) return;
            var zero = new byte[bytes];
            int off = 0;

            while (off < zero.Length && !_cts.IsCancellationRequested)
            {
                int wrote;
                lock (_bassLock)
                {
                    if (_h == 0) return;

                    wrote = PutData(_h, zero, off, zero.Length - off);
                    if (wrote < 0)
                    {
                        if (Bass.LastError == Errors.Ended) return;   // already ended
                        throw new InvalidOperationException($"StreamPutData(silence) failed: {Bass.LastError}");
                    }
                }

                if (wrote == 0) { Thread.Sleep(1); continue; }
                off += wrote;
                Interlocked.Add(ref _pushedOutBytes, wrote);
            }
        }

        /// <summary>
        /// Audio buffered ahead of the playhead, in output-format bytes: what we pushed minus what
        /// BASS has already played. Used instead of <c>BASS_DATA_AVAILABLE</c> because that reports
        /// the playback buffer, which stays empty for a push stream that has not started yet — see
        /// <see cref="_pushedOutBytes"/>. Valid in every state (stopped, playing, paused), so the
        /// prebuffer and the rebuffer watchdog can both rely on it.
        /// </summary>
        int BufferedOutBytes()
        {
            var pushed = Interlocked.Read(ref _pushedOutBytes);
            long played = 0;
            if (_h != 0)
            {
                var pos = Bass.ChannelGetPosition(_h, PositionFlags.Bytes);
                if (pos > 0) played = pos;
            }
            return StreamBufferPolicy.BufferedAhead(pushed, played);
        }


        void AttachVolumeDspIfNeeded()
        {
            if (_h == 0 || _dsp != 0) return;

            var info = Bass.ChannelGetInfo(_h);
            _outIsFloat = (info.Flags & BassFlags.Float) != 0;

            _volDsp = new DSPProcedure((handle, channel, buffer, length, user) =>
            {
                
                float vol = _volume;
                
                if (vol >= 0.9999f) return;
                if (vol <= 0.0001f)
                {
                    unsafe { System.Runtime.CompilerServices.Unsafe.InitBlockUnaligned((void*)buffer, 0, (uint)length); }
                    return;
                }

                if (_outIsFloat)
                {
                    int n = length / 4;
                    unsafe
                    {
                        float* f = (float*)buffer;
                        for (int i = 0; i < n; i++) f[i] *= vol;
                    }
                }
                else
                {
                    int n = length / 2;
                    unsafe
                    {
                        short* s = (short*)buffer;
                        for (int i = 0; i < n; i++)
                        {
                            int v = (int)(s[i] * vol);
                            if (v > short.MaxValue) v = short.MaxValue;
                            else if (v < short.MinValue) v = short.MinValue;
                            s[i] = (short)v;
                        }
                    }
                }
            });

            _dsp = Bass.ChannelSetDSP(_h, _volDsp, IntPtr.Zero, 10);
            if (_dsp == 0)
                _engine._log.Info(nameof(AttachVolumeDspIfNeeded), $"ChannelSetDSP failed: {Bass.LastError}", new EKEventId(0, TextSource.None));
        }

        public void Pause()
        {
            lock (_stateLock)
            {
                if (State != PlaybackState.Playing) return;
                Bass.ChannelPause(_h);
                _playGate.Reset();
                SetState(PlaybackState.Paused);
            }
        }

        public void Resume()
        {
            lock (_stateLock)
            {
                if (State != PlaybackState.Paused) return;
                _playGate.Set();
                if (!Bass.ChannelPlay(_h, false))
                    throw new InvalidOperationException($"ChannelPlay (resume) failed: {Bass.LastError}");
                SetState(PlaybackState.Playing);
            }
        }

        public void StopAndDispose()
        {
            Task? reader, writer, watchdog;
            int h, dsp;
            Stream src;
            bool leaveOpen;

            lock (_stateLock)
            {
                // A source that is still inside Start() reports Stopped although it is about to
                // play — cancelling it is exactly the case we must not skip here.
                if (State == PlaybackState.Stopped && !_starting) return;

                _playGate.Set();
                _pollTimer?.Dispose();
                _pollTimer = null;

                _cts.Cancel();
                _q.CompleteAdding();
                SetState(PlaybackState.Stopped);

                reader = _reader; _reader = null;
                writer = _writer; _writer = null;
                watchdog = _rebufferWatchdog; _rebufferWatchdog = null;
                _rebuffering = false;

                lock (_bassLock)
                {
                    h = _h;
                    _h = 0;              // 🔥 ab hier kann niemand mehr putdata machen
                    dsp = _dsp;
                    _dsp = 0;
                    _volDsp = null;
                }

                src = _source;
                leaveOpen = _leaveOpen;
            }

            if (h != 0)
            {
                try { Bass.ChannelStop(h); } catch { }
                try { Bass.ChannelRemoveSync(h, 0); } catch { }
            }

            _ = Task.Run(async () =>
            {
                try { await SafeAwait(reader); await SafeAwait(writer); await SafeAwait(watchdog); } catch { }

                try { if (dsp != 0) Bass.ChannelRemoveDSP(h, dsp); } catch { }
                try { if (h != 0) Bass.StreamFree(h); } catch { }

                // Guard against double-dispose if Dispose() runs concurrently
                if (Interlocked.Exchange(ref _ctsDisposed, 1) == 0)
                    try { _cts.Dispose(); } catch { }
                if (!leaveOpen) { try { src.Dispose(); } catch { } }
            });
        }

        static Task SafeAwait(Task? t) => t is null ? Task.CompletedTask :
                                          t.IsCompleted ? Task.CompletedTask : t.ContinueWith(_ => { }, TaskScheduler.Default);

        public void Dispose()
        {
            try { _pollTimer?.Dispose(); } catch { }
            if (_dsp != 0) { try { Bass.ChannelRemoveDSP(_h, _dsp); } catch { } _dsp = 0; _volDsp = null; }
            if (_h != 0) { try { Bass.StreamFree(_h); } catch { } _h = 0; }
            _cts.Cancel();
            // Guard against double-dispose if StopAndDispose's async cleanup runs concurrently
            if (Interlocked.Exchange(ref _ctsDisposed, 1) == 0)
                _cts.Dispose();
            if (!_leaveOpen) _source.Dispose();
        }

        public void Set3DSourcePosition(Vector3D position)
        {
            // The smoothing state is only initialised in StartCore, i.e. AFTER the (blocking)
            // prebuffer. PollPosition can never get here earlier because it gates on
            // State == Playing, but this method is public: any other caller reaching it during
            // startup would dereference null and take the whole process down (measured
            // 2026-08-03). Seed from the first position instead of relying on the caller's guard.
            if (_smoothPos is null || _lastPos is null)
            {
                _smoothPos = position;
                _lastPos = position;
                _lastTicks = Stopwatch.GetTimestamp();
            }

            var now = Stopwatch.GetTimestamp();
            var dt = Math.Max(1e-4f, (float)(now - _lastTicks) / Stopwatch.Frequency);

            float alpha = 1f - MathF.Exp(-dt * _smoothHz);
            _smoothPos = Add(_smoothPos, Scale(Sub(position, _smoothPos), alpha));

            var velUnitsPerSec = Scale(Sub(_smoothPos, _lastPos), 1f / dt);
            var velMetersPerSec = Scale(velUnitsPerSec, 1f / _engine.DistanceFactor);

            float v2 = velMetersPerSec.X*velMetersPerSec.X + velMetersPerSec.Y*velMetersPerSec.Y + velMetersPerSec.Z*velMetersPerSec.Z;
            if (v2 < 0.0001f) velMetersPerSec = new Vector3D();
            
            _lastPos = _smoothPos;
            _lastTicks = now;

            if (_h != 0)
                Bass.ChannelSet3DPosition(_h, _smoothPos, null, velMetersPerSec);
        }

        public void Set3DSourcePoller(Func<Vector3D?> positionProvider, int intervalMs = 15)
        {
            _positionProvider = positionProvider ?? throw new ArgumentNullException(nameof(positionProvider));
            _pollTimer?.Dispose();
            _pollTimer = new Timer(_ => PollPosition(), null, intervalMs, intervalMs);
        }

        void PollPosition()
        {
            if (State != PlaybackState.Playing || _positionProvider == null) return;
            // Timer callback: an exception escaping here is unhandled and ends the game process.
            try
            {
                if (_positionProvider() is { } pos) Set3DSourcePosition(pos);
            }
            catch (Exception ex)
            {
                _pollTimer?.Dispose();
                _pollTimer = null;
                _engine._log.Error(nameof(PollPosition), $"3D position poller stopped: {ex.Message}",
                                   new EKEventId(0, TextSource.None));
            }
        }

        void OnEndSync(int handle, int channel, int data, IntPtr user)
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
            {
                _pollTimer?.Dispose();
                _pollTimer = null;
                SetState(PlaybackState.Stopped);
                ThreadPool.QueueUserWorkItem(_ => _engine.OnSourceEnded(_id));
            }
        }

        async Task ReadLoop()
        {
            // Arrival profile of the source stream — the one measurement that separates "the plugin
            // buffers somewhere" from "the bytes genuinely arrive in one burst at the end". Both the
            // plugin path and the EchokrauTTS wrapper have been cleared by code reading alone, which
            // cannot both be true; this logs what actually reaches us.
            var arrival = Stopwatch.StartNew();
            long totalBytes = 0;
            int blocks = 0;
            long firstBlockMs = -1;
            var firstArrivals = new List<string>(ArrivalSampleCount);

            try
            {
                int frameIn = Math.Max(1, _bytesPerSampleIn * _ch);
                int readBytes = Math.Max(frameIn, _sr * frameIn * _readChunkMs / 1000);

                var buf = new byte[readBytes];
                var carry = new MemoryStream(capacity: readBytes * 2);

                while (_prefetchQueue.Count > 0)
                {
                    var p = _prefetchQueue.Dequeue();
                    await EnqueueAligned(p, frameIn, carry).ConfigureAwait(false);
                }

                while (!_cts.IsCancellationRequested)
                {
                    int n = await _source.ReadAsync(buf.AsMemory(0, buf.Length), _cts.Token).ConfigureAwait(false);
                    if (n <= 0) break;

                    blocks++;
                    totalBytes += n;
                    RecordArrival(arrival, n, ref firstBlockMs, firstArrivals);

                    if (_autoDetectWav && !_headerChecked && !_source.CanSeek)
                        _headerChecked = true;

                    carry.Write(buf, 0, n);

                    while (carry.Length >= frameIn)
                    {
                        int whole = (int)(carry.Length / frameIn) * frameIn;
                        if (whole == 0) break;

                        int outLen = Math.Min(whole, readBytes * 2);
                        var chunk = new byte[outLen];

                        carry.Position = 0;
                        int copied = await carry.ReadAsync(chunk, 0, outLen, _cts.Token).ConfigureAwait(false);

                        int leftoverLen = (int)(carry.Length - copied);
                        if (leftoverLen > 0)
                        {
                            var tmp = ArrayPool<byte>.Shared.Rent(leftoverLen);
                            try
                            {
                                await carry.ReadAsync(tmp, 0, leftoverLen, _cts.Token).ConfigureAwait(false);
                                carry.SetLength(0);
                                await carry.WriteAsync(tmp, 0, leftoverLen, _cts.Token).ConfigureAwait(false);
                            }
                            finally
                            {
                                ArrayPool<byte>.Shared.Return(tmp);
                            }
                        }
                        else
                        {
                            carry.SetLength(0);
                        }

                        if (copied > 0)
                        {
                            var send = chunk;
                            if (copied != chunk.Length)
                            {
                                send = new byte[copied];
                                Buffer.BlockCopy(chunk, 0, send, 0, copied);
                            }
                            _q.Add(send, _cts.Token);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                LogArrivalProfile(arrival.ElapsedMilliseconds, totalBytes, blocks, firstBlockMs, firstArrivals);
                _readerDone = true;
                _q.CompleteAdding();
            }
        }

        /// <summary>How many individual block arrivals are listed verbatim in the profile line.</summary>
        const int ArrivalSampleCount = 8;

        /// <summary>
        /// Notes when a block arrived, for <see cref="LogArrivalProfile"/>. Kept out of the read
        /// loop's body so the diagnostic doesn't add branches to an already dense method.
        /// </summary>
        static void RecordArrival(Stopwatch arrival, int bytes, ref long firstBlockMs, List<string> firstArrivals)
        {
            if (firstBlockMs < 0) firstBlockMs = arrival.ElapsedMilliseconds;
            if (firstArrivals.Count < ArrivalSampleCount)
                firstArrivals.Add($"{arrival.ElapsedMilliseconds}ms/{bytes}B");
        }

        /// <summary>
        /// One line per finished source stream describing HOW the bytes arrived. Read it like this:
        /// <list type="bullet">
        /// <item>first block late and roughly equal to the total time, few blocks → the source sent
        /// one burst at the end; nothing downstream of here can make that progressive.</item>
        /// <item>first block early, many blocks spread over the elapsed time → delivery IS
        /// progressive and any remaining "waits for the whole clip" feeling is downstream
        /// (cushion / BASS push), where <c>WaitForCushion</c>'s line applies.</item>
        /// </list>
        /// Logged for every source (files included) so a local file gives the healthy reference
        /// profile to compare a network stream against.
        /// </summary>
        void LogArrivalProfile(long elapsedMs, long totalBytes, int blocks, long firstBlockMs, List<string> firstArrivals)
        {
            if (blocks == 0) return;

            var bytesPerSecond = Math.Max(1, _sr * Math.Max(1, _bytesPerSampleIn * _ch));
            var audioSeconds = totalBytes / (double)bytesPerSecond;
            var rate = elapsedMs > 0 ? audioSeconds / (elapsedMs / 1000.0) : 0;

            _engine._log.Debug(nameof(ReadLoop),
                $"Source arrival profile: {totalBytes} bytes ≈ {audioSeconds:F2}s audio in {elapsedMs}ms " +
                $"via {blocks} block(s); first block after {firstBlockMs}ms; " +
                $"≈{rate:F2}x real-time; first arrivals [{string.Join(", ", firstArrivals)}]",
                new EKEventId(0, TextSource.None));
        }

        async Task EnqueueAligned(byte[] data, int frameIn, MemoryStream carry)
        {
            carry.Write(data, 0, data.Length);
            while (carry.Length >= frameIn)
            {
                int whole = (int)(carry.Length / frameIn) * frameIn;
                int outLen = Math.Min(whole, Math.Max(data.Length, frameIn) * 2);
                var chunk = new byte[outLen];

                carry.Position = 0;
                int copied = await carry.ReadAsync(chunk, 0, outLen, _cts.Token).ConfigureAwait(false);

                int leftoverLen = (int)(carry.Length - copied);
                if (leftoverLen > 0)
                {
                    var tmp = ArrayPool<byte>.Shared.Rent(leftoverLen);
                    try
                    {
                        await carry.ReadAsync(tmp, 0, leftoverLen, _cts.Token).ConfigureAwait(false);
                        carry.SetLength(0);
                        await carry.WriteAsync(tmp, 0, leftoverLen, _cts.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(tmp);
                    }
                }
                else carry.SetLength(0);

                if (copied > 0)
                {
                    var send = chunk;
                    if (copied != chunk.Length)
                    {
                        send = new byte[copied];
                        Buffer.BlockCopy(chunk, 0, send, 0, copied);
                    }
                    _q.Add(send, _cts.Token);
                }
            }
        }
        
        void ApplyFadeIn16LE(byte[] pcm)
        {
            if (_fadePos >= _fadeTotalSamples) return;

            int samples = pcm.Length / 2;
            for (int i = 0; i < samples && _fadePos < _fadeTotalSamples; i++, _fadePos++)
            {
                float k = _fadePos / (float)_fadeTotalSamples;  // 0..1
                short s = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * 2, 2));
                int v = (int)(s * k);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2, 2), (short)v);
            }
        }

        
        void ApplyFadeInFloat(byte[] floatBytes)
        {
            if (_fadePos >= _fadeTotalSamples) return;

            var samples = MemoryMarshal.Cast<byte, float>(floatBytes.AsSpan());
            for (int i = 0; i < samples.Length && _fadePos < _fadeTotalSamples; i++, _fadePos++)
                samples[i] *= _fadePos / (float)_fadeTotalSamples;
        }
        
        const int _popKillSamples = 512; // tweak: 256..1024 sinnvoll

        static void KillFirstPcm16LeSamples(byte[] pcm, int samplesToKill)
        {
            var s = MemoryMarshal.Cast<byte, short>(pcm.AsSpan());
            int kill = Math.Min(samplesToKill, s.Length);
            for (int i = 0; i < kill; i++) s[i] = 0;
        }

        static void KillFirstFloatSamples(byte[] floats, int samplesToKill)
        {
            var f = MemoryMarshal.Cast<byte, float>(floats.AsSpan());
            int kill = Math.Min(samplesToKill, f.Length);
            for (int i = 0; i < kill; i++) f[i] = 0f;
        }
        
        async Task WriteLoop()
        {
            try
            {
                foreach (var chunk0 in _q.GetConsumingEnumerable(_cts.Token))
                {
                    _playGate.Wait(_cts.Token);
                    
                    var chunk = chunk0;

                    if (!_startupChecked)
                    {
                        int need = 12 - _startupProbeLen;
                        int take = Math.Min(need, chunk.Length);
                        if (take > 0)
                        {
                            Buffer.BlockCopy(chunk, 0, _startupProbe, _startupProbeLen, take);
                            _startupProbeLen += take;
                        }

                        if (_startupProbeLen >= 12)
                        {
                            if (LooksLikeRiffWave12(_startupProbe))
                            {
                                _startupSkipBytes = 44;
                            }
                            _startupChecked = true;
                        }
                    }

                    if (_startupSkipBytes > 0)
                    {
                        int skip = Math.Min(_startupSkipBytes, chunk.Length);
                        _startupSkipBytes -= skip;

                        if (skip == chunk.Length)
                            continue; 

                        var trimmed = new byte[chunk.Length - skip];
                        Buffer.BlockCopy(chunk, skip, trimmed, 0, trimmed.Length);
                        chunk = trimmed;
                    }
                    
                    if (_fadePos == 0)
                    {
                        if (_isIEEEFloatIn)
                        {
                            KillFirstFloatSamples(chunk, _popKillSamples);
                        }
                        else if (_bitsIn == 16)
                        {
                            KillFirstPcm16LeSamples(chunk, _popKillSamples);
                        }
                    }

                    if (_convertToFloat)
                    {
                        int samples = chunk.Length / _bytesPerSampleIn;
                        int outBytes = samples * 4;
                        var outBuf = new byte[outBytes];

                        PcmIntToFloat(chunk, _bytesPerSampleIn * 8, outBuf);

                        if (_fadePos == 0) // Pop-Killer nach Conversion
                            KillFirstFloatSamples(outBuf, _popKillSamples);

                        ApplyFadeInFloat(outBuf);
                        await PushAll(outBuf).ConfigureAwait(false);
                    }
                    else if (_isIEEEFloatIn)
                    {
                        ApplyFadeInFloat(chunk);
                        await PushAll(chunk).ConfigureAwait(false);
                    }
                    else if (_bitsIn == 16)
                    {
                        ApplyFadeIn16LE(chunk);
                        await PushAll(chunk).ConfigureAwait(false);
                        continue;
                    }
                    else
                    {
                        await PushAll(chunk).ConfigureAwait(false);
                    }

                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (!_cts.IsCancellationRequested)
                {
                    lock (_bassLock)
                    {
                        if (_h != 0)
                            Bass.StreamPutData(_h, IntPtr.Zero, (int)StreamProcedureType.End);
                    }
                }
            }

        }

        async Task PushAll(byte[] data)
        {
            if (Interlocked.Read(ref _audibleAtOutByte) < 0)
            {
                int onset = AudibleOnset.FirstAudibleByte(data, _bytesPerSampleOut == 4);
                if (onset >= 0)
                    Interlocked.Exchange(ref _audibleAtOutByte, Interlocked.Read(ref _pushedOutBytes) + onset);
            }

            int offset = 0;
            while (offset < data.Length && !_cts.IsCancellationRequested)
            {
                _playGate.Wait(_cts.Token);

                int wrote;
                lock (_bassLock)
                {
                    if (_h == 0) return;

                    wrote = PutData(_h, data, offset, data.Length - offset);
                    if (wrote < 0)
                    {
                        if (Bass.LastError == Errors.Ended) return;
                        throw new InvalidOperationException($"StreamPutData failed: {Bass.LastError}");
                    }
                }

                if (wrote == 0) { await Task.Delay(5, _cts.Token).ConfigureAwait(false); continue; }
                offset += wrote;
                Interlocked.Add(ref _pushedOutBytes, wrote);
            }
        }


        static Vector3D Sub(Vector3D a, Vector3D b) => new(a.X-b.X, a.Y-b.Y, a.Z-b.Z);
        static Vector3D Add(Vector3D a, Vector3D b) => new(a.X+b.X, a.Y+b.Y, a.Z+b.Z);
        static Vector3D Scale(Vector3D a, float s) => new(a.X*s, a.Y*s, a.Z*s);

        static void PcmIntToFloat(ReadOnlySpan<byte> inBuf, int bitsPerSample, Span<byte> outBuf)
        {
            var dst = MemoryMarshal.Cast<byte, float>(outBuf);
            int bps = bitsPerSample / 8;
            int samples = inBuf.Length / bps;

            if (bitsPerSample == 24)
            {
                int j = 0;
                for (int i = 0; i < samples; i++, j += 3)
                {
                    int v = (sbyte)inBuf[j + 2];
                    v = (v << 8) | inBuf[j + 1];
                    v = (v << 8) | inBuf[j + 0];
                    dst[i] = Math.Clamp(v / 8388608f, -1f, 1f);
                }
            }
            else if (bitsPerSample == 32)
            {
                for (int i = 0; i < samples; i++)
                {
                    int v = BinaryPrimitives.ReadInt32LittleEndian(inBuf.Slice(i * 4, 4));
                    dst[i] = Math.Clamp(v / 2147483648f, -1f, 1f);
                }
            }
            else
            {
                for (int i = 0; i < samples; i++)
                {
                    short v = BinaryPrimitives.ReadInt16LittleEndian(inBuf.Slice(i * 2, 2));
                    dst[i] = Math.Clamp(v / 32768f, -1f, 1f);
                }
            }
        }

        static int PutData(int handle, byte[] buffer, int offset, int count)
        {
            if (count <= 0) return 0;
            if (offset == 0) return Bass.StreamPutData(handle, buffer, count);
            var gch = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                var ptr = IntPtr.Add(gch.AddrOfPinnedObject(), offset);
                return Bass.StreamPutData(handle, ptr, count);
            }
            finally { gch.Free(); }
        }

        void SetState(PlaybackState s) { lock (_stateLock) { State = s; } }

        sealed class WavFormat
        {
            public int SampleRate;
            public int Channels;
            public int BitsPerSample;
            public bool IsIEEEFloat;
            public short AudioFormat; // <—

            public WavFormat(int sr, int ch, int bps, bool f, short af)
            { SampleRate = sr; Channels = ch; BitsPerSample = bps; IsIEEEFloat = f; AudioFormat = af; }
        }

        static bool TryConsumeAllWavHeadersSeekable(ILogService log, Stream s, out WavFormat fmt)
        {
            fmt = default!;
            if (!s.CanSeek) return false;

            long start = s.Position;

            // loop: WAV → data → if data starts with RIFF/WAVE again, repeat
            Span<byte> probe = stackalloc byte[12];
            for (int depth = 0; depth < 4; depth++)
            {
                long pos0 = s.Position;
                if (!TryConsumeWavHeaderSeekable(log, s, out fmt))
                {
                    s.Position = start;
                    return false;
                }

                // We are now positioned at the "data" payload (for THIS header)
                long dataPos = s.Position;

                int got = s.Read(probe);
                s.Position = dataPos;

                if (got < 12) return true;

                bool looksLikeRiff =
                    probe.Slice(0, 4).SequenceEqual("RIFF"u8) &&
                    probe.Slice(8, 4).SequenceEqual("WAVE"u8);

                if (!looksLikeRiff)
                    return true; // audio payload is not another WAV header → done

                // payload is another WAV file header → continue loop (nested WAV)
            }

            return true;
        }

        static bool TryConsumeWavHeaderSeekable(ILogService log, Stream s, out WavFormat fmt)
        {
            fmt = default!;
            long start = s.Position;
            var br = new BinaryReader(s, System.Text.Encoding.ASCII, leaveOpen: true);
            try
            {
                if (new string(br.ReadChars(4)) != "RIFF") { s.Position = start; return false; }
                br.ReadUInt32();
                if (new string(br.ReadChars(4)) != "WAVE") { s.Position = start; return false; }

                short audioFormat = 1;
                short channels = 1;
                int sampleRate = 24000;
                short bitsPerSample = 16;
                bool isFloat = false;
                bool haveFmt = false;
                long dataPos = -1;

                while (s.Position + 8 <= s.Length)
                {
                    string id = new string(br.ReadChars(4));
                    uint len = br.ReadUInt32();
                    long next = s.Position + len + (len & 1);

                    if (id == "fmt ")
                    {
                        audioFormat = br.ReadInt16();
                        channels = br.ReadInt16();
                        sampleRate = br.ReadInt32();
                        br.ReadInt32(); br.ReadInt16();
                        bitsPerSample = br.ReadInt16();
                        if (len > 16)
                        {
                            short cbSize = br.ReadInt16();
                            if (audioFormat == unchecked((short)0xFFFE) && cbSize >= 22)
                            {
                                br.ReadInt16();
                                br.ReadInt32();
                                var guid = new Guid(br.ReadBytes(16));
                                var ieee = new Guid("00000003-0000-0010-8000-00AA00389B71");
                                isFloat = guid == ieee;
                                int consumed = 2 + 4 + 16;
                                int left = cbSize - consumed;
                                if (left > 0) br.ReadBytes(left);
                            }
                        }
                        else isFloat = (audioFormat == 3);
                        haveFmt = true;
                    }
                    else if (id == "data")
                    {
                        dataPos = s.Position;
                        break;
                    }
                    else if (id == "fact")
                    {
                        s.Position = next;
                    }
                    else
                    {
                        s.Position = next;
                    }
                }

                if (!haveFmt || dataPos < 0) { s.Position = start; return false; }
                s.Position = dataPos;
                fmt = new WavFormat(sampleRate, channels, bitsPerSample, (audioFormat == 3) || isFloat, audioFormat);
                
                return true;
            }
            catch (Exception ex)
            {
                log.Info(nameof(TryConsumeWavHeaderSeekable), $"WAV header parse failed: {ex.Message}", new EKEventId(0, TextSource.None));
                s.Position = start;
                return false;
            }
        }

        static void TrySniffAndStripWavHeaderNonSeek(Stream s, Queue<byte[]> outQueue, out WavFormat? fmt)
        {
            fmt = null;
            using var ms = new MemoryStream();
            var tmp = new byte[4096];
            const int MaxHeaderBytes = 2 * 1024 * 1024;

            int dataStart = -1;
            short audioFormat = 1;
            short channels = 1;
            int sampleRate = 24000;
            short bitsPerSample = 16;
            bool isFloat = false;

            int total = 0;
            while (total < MaxHeaderBytes)
            {
                int n = s.Read(tmp, 0, tmp.Length);
                if (n <= 0) break;
                ms.Write(tmp, 0, n);
                total += n;

                var span = ms.GetBuffer().AsSpan(0, (int)ms.Length);

                if (span.Length >= 12 &&
                    span.Slice(0, 4).SequenceEqual("RIFF"u8) &&
                    span.Slice(8, 4).SequenceEqual("WAVE"u8))
                {
                    int pos = 12;

                    while (pos + 8 <= span.Length)
                    {
                        var id = span.Slice(pos, 4); pos += 4;
                        if (pos + 4 > span.Length) break;

                        uint len = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos, 4));
                        pos += 4;

                        long next = (long)pos + len + (len % 2 == 1 ? 1 : 0);
                        if (next > span.Length) { pos -= 8; break; }

                        if (id.SequenceEqual("fmt "u8))
                        {
                            if (len >= 16)
                            {
                                audioFormat = BinaryPrimitives.ReadInt16LittleEndian(span.Slice(pos, 2));
                                channels = BinaryPrimitives.ReadInt16LittleEndian(span.Slice(pos + 2, 2));
                                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(pos + 4, 4));
                                bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(span.Slice(pos + 14, 2));
                                isFloat = (audioFormat == 3);
                            }
                        }
                        else if (id.SequenceEqual("data"u8))
                        {
                            dataStart = pos;
                            fmt = new WavFormat(sampleRate, channels, bitsPerSample, (audioFormat == 3) || isFloat, audioFormat);

                            int payloadLen = (int)ms.Length - dataStart;
                            if (payloadLen > 0)
                            {
                                var payload = new byte[payloadLen];
                                span.Slice(dataStart, payloadLen).CopyTo(payload);
                                outQueue.Enqueue(payload);
                            }
                            return;
                        }

                        pos = (int)next;
                    }
                }
                else
                {
                    outQueue.Enqueue(ms.ToArray());
                    return;
                }
            }

            outQueue.Enqueue(ms.ToArray());
        }
    }
}
