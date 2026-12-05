using System;
using Dalamud.Plugin.Services;
using Echokraut.DataClasses;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Echotools.Logging.Services;

namespace Echokraut.Services.GameHooks;

public class GameHookFactory : IGameHookFactory
{
    internal const string SignatureNotFound = "signature not found";

    private readonly ILogService _log;
    private readonly ISigScanner _sigScanner;
    private readonly IGameInteropProvider _interop;
    private readonly IGameHookStatus _status;

    public GameHookFactory(ILogService log, ISigScanner sigScanner, IGameInteropProvider interop, IGameHookStatus status)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _sigScanner = sigScanner ?? throw new ArgumentNullException(nameof(sigScanner));
        _interop = interop ?? throw new ArgumentNullException(nameof(interop));
        _status = status ?? throw new ArgumentNullException(nameof(status));
    }

    public bool TryCreate<T>(string name, string signature, T detour, Action<IGameHook<T>?> assign) where T : Delegate
    {
        var eventId = new EKEventId(0, TextSource.None);
        if (!_sigScanner.TryScanText(signature, out var address))
        {
            _log.Error(nameof(TryCreate), $"Failed to hook into {name}: {SignatureNotFound}", eventId);
            _status.Record(new GameHookState(name, false, SignatureNotFound));
            return false;
        }

        IGameHook<T>? hook = null;
        try
        {
            hook = CreateHook(address, detour);
            assign(hook);
            hook.Enable();
        }
        catch (Exception ex)
        {
            assign(null);
            try { hook?.Dispose(); }
            catch (Exception disposeEx) { _log.Warning(nameof(TryCreate), $"Disposing the failed {name} hook threw: {disposeEx.Message}", eventId); }
            var reason = $"{ex.GetType().Name}: {ex.Message}";
            _log.Error(nameof(TryCreate), $"Failed to hook into {name}: {reason}", eventId);
            _status.Record(new GameHookState(name, false, reason));
            return false;
        }

        _log.Info(nameof(TryCreate), $"Hooked into {name}", eventId);
        _status.Record(new GameHookState(name, true, null));
        return true;
    }

    // Seam: Dalamud's Hook<T> cannot be built outside Dalamud, so tests override the creation.
    protected virtual IGameHook<T> CreateHook<T>(nint address, T detour) where T : Delegate =>
        new DalamudGameHook<T>(_interop.HookFromAddress(address, detour));
}
