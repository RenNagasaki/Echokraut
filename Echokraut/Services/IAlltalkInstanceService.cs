using Echokraut.DataClasses;
using Echotools.Logging.DataClasses;
using System;

namespace Echokraut.Services;

/// <summary>
/// Start and stop of an existing local AllTalk install. New installs are no longer offered
/// (0.20.0.0): the AllTalk download is gone and EchokrauTTS replaced it.
/// </summary>
public interface IAlltalkInstanceService
{
    event Action? OnInstanceReady;

    bool InstanceRunning { get; }
    bool InstanceStarting { get; }
    bool InstanceStopping { get; }
    bool IsWindows { get; }
    bool IsCudaInstalled { get; }

    void StartInstance();
    void StopInstance(EKEventId eventId);
}
