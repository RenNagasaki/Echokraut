using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Helper.Functional.GameVoice;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Echotools.Logging.Services;

namespace Echokraut.Services;

/// <inheritdoc cref="IGameVoiceCharacterService"/>
public sealed class GameVoiceCharacterService : IGameVoiceCharacterService, IDisposable
{
    internal const string EmbeddedResource = "Echokraut.Resources.GameVoiceCharacters.json";
    internal const string EditsFile = "game_voice_character_edits.json";
    internal const string LegacyAliasFile = "game_voice_aliases.json";
    internal const string LegacySplitsFile = "game_voice_actor_splits.json";

    private static readonly JsonSerializerOptions ReadOpts = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonSerializerOptions WriteOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly EKEventId Event = new(0, TextSource.None);

    private readonly ILogService _log;
    private readonly string _configDirectory;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();

    private readonly GameVoiceCharacterFile? _embedded;
    private GameVoiceCharacterFile? _remote;
    private GameVoiceCharacterEditsFile _edits;
    private volatile GameVoiceCharacterSet _current;

    public event Action? Changed;

    /// <summary>The remote copy is fetched in the background; until then embedded + local edits apply.</summary>
    public GameVoiceCharacterService(ILogService log, string configDirectory, string? remoteUrl)
        : this(log, configDirectory, remoteUrl, DefaultFetch, TimeProvider.System)
    {
    }

    internal GameVoiceCharacterService(ILogService log, string configDirectory, string? remoteUrl,
        Func<string, CancellationToken, Task<string>>? fetch, TimeProvider? time = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _configDirectory = configDirectory ?? "";
        _time = time ?? TimeProvider.System;

        _embedded = Supported(ReadEmbedded(), "embedded GameVoiceCharacters.json");
        _edits = ReadEdits();
        NoteLegacyFile(LegacyAliasFile);
        NoteLegacyFile(LegacySplitsFile);
        _current = GameVoiceCharacterMerge.Build(_embedded, _edits);

        if (fetch != null && !string.IsNullOrWhiteSpace(remoteUrl))
        {
            var token = _cts.Token;
            RemoteLoad = Task.Run(() => LoadRemoteAsync(fetch, remoteUrl, token));
        }
    }

    /// <summary>The background fetch (tests await it); completed when there is none.</summary>
    internal Task RemoteLoad { get; } = Task.CompletedTask;

    internal string EditsPath => Path.Combine(_configDirectory, EditsFile);

    public GameVoiceCharacterSet Current => _current;

    private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

    public GameVoiceCharacterOpResult Apply(GameVoiceCharacterOp op)
    {
        ArgumentNullException.ThrowIfNull(op);
        return Commit(edits => GameVoiceCharacterEdits.Fold(edits, _current, op, UtcNow));
    }

    public GameVoiceCharacterOpResult ResetToBase(string characterId) =>
        Commit(edits => GameVoiceCharacterEdits.ResetToBase(edits, _current, characterId ?? "", UtcNow));

    public void ReloadEdits()
    {
        lock (_lock)
        {
            _edits = ReadEdits();
            _current = GameVoiceCharacterMerge.Build(BaseFile, _edits);
        }
        RaiseChanged();
    }

    private GameVoiceCharacterOpResult Commit(Func<GameVoiceCharacterEditsFile, GameVoiceCharacterFoldResult> fold)
    {
        GameVoiceCharacterFoldResult result;
        lock (_lock)
        {
            result = fold(_edits);
            if (!result.Result.Success || !result.Changed) return result.Result;
            _edits = result.Edits;
            SaveEdits(_edits);
            _current = GameVoiceCharacterMerge.Build(BaseFile, _edits);
        }
        RaiseChanged();
        return result.Result;
    }

    public GameVoiceCharacterFile ExportForRepo(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        GameVoiceCharacterSet set;
        GameVoiceCharacterFile? baseFile;
        lock (_lock)
        {
            set = _current;
            baseFile = BaseFile;
        }

        var file = BuildExport(set, baseFile);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        WriteAtomically(path, JsonSerializer.Serialize(file, WriteOpts));
        return file;
    }

    /// <summary>The merged set in base format: hidden and superseded characters left out, everything sorted.</summary>
    internal static GameVoiceCharacterFile BuildExport(GameVoiceCharacterSet set, GameVoiceCharacterFile? baseFile)
    {
        var baseIds = new HashSet<string>((baseFile?.Characters ?? new List<GameVoiceCharacterEntry>()).Select(c => c.Id), StringComparer.Ordinal);
        var exported = set.Characters.Where(c => c.IsActive).ToList();
        var taken = new HashSet<string>(exported.Select(c => c.Id), StringComparer.Ordinal);
        taken.UnionWith(baseIds);

        var entries = new List<GameVoiceCharacterEntry>();
        foreach (var c in exported)
        {
            var id = c.Id;
            if (id.StartsWith(GameVoiceCharacterId.UserPrefix, StringComparison.Ordinal))
            {
                var stripped = id[GameVoiceCharacterId.UserPrefix.Length..];
                if (stripped.Length > 0 && !taken.Contains(stripped))
                {
                    taken.Add(stripped);
                    id = stripped;
                }
            }
            entries.Add(new GameVoiceCharacterEntry
            {
                Id = id,
                DisplayName = c.DisplayName,
                NpcIds = c.NpcIds.Select(i => i.Value).Distinct().OrderBy(i => i).ToList(),
                Names = c.Names.Select(n => n.Value).OrderBy(n => n, StringComparer.Ordinal).ToList(),
                Tokens = c.Tokens.Select(t => t.Value).OrderBy(t => t, StringComparer.Ordinal).ToList(),
                ContextNames = c.ContextNames.Select(n => n.Value.Clone()).OrderBy(n => n.MatchKey(), StringComparer.Ordinal).ToList(),
                Splits = c.Splits.Select(s => s.Value.Clone()).OrderBy(s => s.Language, StringComparer.Ordinal).ToList(),
                Disabled = c.Disabled,
                Comment = c.Comment,
            });
        }

        var baseComments = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var t in baseFile?.IgnoredTokens ?? new List<GameVoiceCharacterIgnoredToken>())
            if (t != null) baseComments.TryAdd(VoiceExtractKey.Normalize(t.Token ?? ""), t.Comment ?? "");

        return new GameVoiceCharacterFile
        {
            Version = GameVoiceCharacterFile.SupportedVersion,
            GenericNames = set.GenericNames.Select(g => g.Value).OrderBy(g => g, StringComparer.Ordinal).ToList(),
            IgnoredTokens = set.IgnoredTokens.Select(t => t.Value).OrderBy(t => t, StringComparer.Ordinal)
                .Select(t => new GameVoiceCharacterIgnoredToken { Token = t, Comment = baseComments.GetValueOrDefault(t, "") })
                .ToList(),
            Characters = entries.OrderBy(e => e.Id, StringComparer.Ordinal).ToList(),
        };
    }

    public IReadOnlyList<string> OwnCharactersCoveredBy(GameVoiceCharacterFile exported)
    {
        ArgumentNullException.ThrowIfNull(exported);
        GameVoiceCharacterEditsFile edits;
        GameVoiceCharacterSet set;
        lock (_lock)
        {
            edits = _edits;
            set = _current;
        }
        var entries = (exported.Characters ?? new List<GameVoiceCharacterEntry>()).Where(e => e != null).ToList();
        return edits.Characters
            .Where(d => d.Created && set.Find(d.Id)?.Origin == GameVoiceCharacterOrigin.Own)
            .Where(d => entries.Any(e => GameVoiceCharacterMerge.IsContainedIn(d, e)))
            .Select(d => d.Id)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
    }

    private GameVoiceCharacterFile? BaseFile => _remote ?? _embedded;

    private async Task LoadRemoteAsync(Func<string, CancellationToken, Task<string>> fetch, string url, CancellationToken ct)
    {
        GameVoiceCharacterFile? remote;
        try
        {
            var json = await fetch(url, ct).ConfigureAwait(false);
            remote = Supported(JsonSerializer.Deserialize<GameVoiceCharacterFile>(json, ReadOpts), $"remote {url}");
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            // Never critical: the embedded copy still applies.
            _log.Warning(nameof(LoadRemoteAsync), $"Remote {url} unavailable, using the embedded copy: {ex.Message}", Event);
            return;
        }
        if (remote == null) return;
        lock (_lock)
        {
            _remote = remote;
            _current = GameVoiceCharacterMerge.Build(BaseFile, _edits);
        }
        RaiseChanged();
    }

    private GameVoiceCharacterFile? Supported(GameVoiceCharacterFile? file, string what)
    {
        if (file == null) return null;
        if (file.Version <= GameVoiceCharacterFile.SupportedVersion) return file;
        _log.Warning(nameof(Supported),
            $"The {what} has version {file.Version}, this build reads up to {GameVoiceCharacterFile.SupportedVersion}; ignored.", Event);
        return null;
    }

    private GameVoiceCharacterFile? ReadEmbedded()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedResource);
            return stream == null ? null : JsonSerializer.Deserialize<GameVoiceCharacterFile>(stream, ReadOpts);
        }
        catch (Exception ex)
        {
            _log.Warning(nameof(ReadEmbedded), $"Embedded {EmbeddedResource} unreadable: {ex.Message}", Event);
            return null;
        }
    }

    private GameVoiceCharacterEditsFile ReadEdits()
    {
        if (string.IsNullOrEmpty(_configDirectory) || !File.Exists(EditsPath)) return new GameVoiceCharacterEditsFile();
        try
        {
            var edits = JsonSerializer.Deserialize<GameVoiceCharacterEditsFile>(File.ReadAllText(EditsPath), ReadOpts)
                        ?? throw new JsonException("empty document");
            if (edits.Version > GameVoiceCharacterEditsFile.SupportedVersion)
                throw new JsonException($"version {edits.Version} is newer than this build reads");
            return edits.Clone();
        }
        catch (Exception ex)
        {
            // Kept next to it instead of overwritten: the next Apply would replace the user's edits.
            var backup = $"{EditsPath}.broken-{UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}";
            try { File.Move(EditsPath, backup, overwrite: true); }
            catch (Exception moveEx) { _log.Warning(nameof(ReadEdits), $"Could not move {EditsPath} aside: {moveEx.Message}", Event); }
            _log.Warning(nameof(ReadEdits), $"{EditsPath} unreadable ({ex.Message}); moved to {backup}, starting without local edits.", Event);
            return new GameVoiceCharacterEditsFile();
        }
    }

    private void SaveEdits(GameVoiceCharacterEditsFile edits)
    {
        if (string.IsNullOrEmpty(_configDirectory)) return;
        try
        {
            Directory.CreateDirectory(_configDirectory);
            WriteAtomically(EditsPath, JsonSerializer.Serialize(edits, WriteOpts));
        }
        catch (Exception ex)
        {
            _log.Warning(nameof(SaveEdits), $"Game-voice character edits not saved: {ex.Message}", Event);
        }
    }

    private static void WriteAtomically(string path, string content)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, content);
        File.Move(temp, path, overwrite: true);
    }

    private void NoteLegacyFile(string file)
    {
        if (string.IsNullOrEmpty(_configDirectory) || !File.Exists(Path.Combine(_configDirectory, file))) return;
        _log.Info(nameof(GameVoiceCharacterService),
            $"{file} in the plugin config folder is no longer read (replaced by {EditsFile}); it is ignored.", Event);
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { _log.Warning(nameof(RaiseChanged), $"Changed handler failed: {ex.Message}", Event); }
    }

    private static async Task<string> DefaultFetch(string url, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        return await http.GetStringAsync(url, ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
