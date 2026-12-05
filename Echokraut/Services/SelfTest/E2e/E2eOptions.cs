using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Echokraut.DataClasses;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// Config options a stage changes for its duration (plan › Run state, <c>touchedOptions</c>). The first
/// <see cref="Set"/> of an option records its old value in <see cref="E2eState.TouchedOptions"/> (JSON,
/// survives a reload); <see cref="Restore"/> puts it back and drops the record. Options are top-level
/// properties of <see cref="Configuration"/> addressed by name (<c>nameof(Configuration.VoiceChat)</c>), or a
/// per-source log option <c>LogSource:&lt;TextSource&gt;:&lt;property&gt;</c> (<see cref="LogSourceOption"/>).
/// </summary>
public static class E2eOptions
{
    private const string LogSourcePrefix = "LogSource:";

    /// <summary>The name of a <see cref="LogSourceConfig"/> option of one log source, e.g. <c>LogSource:None:JumpToBottom</c>.</summary>
    public static string LogSourceOption(TextSource source, string property) => $"{LogSourcePrefix}{source}:{property}";

    public static void Set<T>(E2eState state, Configuration config, string name, T value)
    {
        var option = Resolve(config, name);
        if (!state.TouchedOptions.ContainsKey(name))
            state.TouchedOptions[name] = JsonSerializer.Serialize(option.Get(), option.Type);
        option.Set(value);
    }

    /// <summary>Restores <paramref name="names"/> (null = every touched option); returns the restored names.</summary>
    public static IReadOnlyList<string> Restore(E2eState state, Configuration config, IEnumerable<string>? names = null)
    {
        var restored = new List<string>();
        foreach (var name in (names ?? state.TouchedOptions.Keys).ToList())
        {
            if (!state.TouchedOptions.TryGetValue(name, out var json)) continue;
            var option = Resolve(config, name);
            option.Set(JsonSerializer.Deserialize(json, option.Type));
            state.TouchedOptions.Remove(name);
            restored.Add(name);
        }
        return restored;
    }

    private sealed record Option(Type Type, Func<object?> Get, Action<object?> Set);

    private static Option Resolve(Configuration config, string name)
    {
        if (!name.StartsWith(LogSourcePrefix, StringComparison.Ordinal))
        {
            var prop = Writable(typeof(Configuration), name);
            return new Option(prop.PropertyType, () => prop.GetValue(config), v => prop.SetValue(config, v));
        }
        var parts = name.Split(':');
        if (parts.Length != 3 || !Enum.TryParse<TextSource>(parts[1], out var source) || !Enum.IsDefined(source)
            || !string.Equals(source.ToString(), parts[1], StringComparison.Ordinal))
            throw new ArgumentException($"'{name}' names no log source.", nameof(name));
        var logProp = Writable(typeof(LogSourceConfig), parts[2]);
        var target = config.GetLogSource(source);
        return new Option(logProp.PropertyType, () => logProp.GetValue(target), v => logProp.SetValue(target, v));
    }

    private static PropertyInfo Writable(Type type, string name) =>
        type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) is { CanRead: true, CanWrite: true } p
            ? p
            : throw new ArgumentException($"{type.Name} has no writable option '{name}'.", nameof(name));
}
