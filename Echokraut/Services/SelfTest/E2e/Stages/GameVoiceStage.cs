using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Echokraut.Helper.Functional.GameVoice;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;

namespace Echokraut.Services.SelfTest.E2e.Stages;

/// <summary>
/// Build step B6 (plan › Coverage, R2/R5): the game voice on the local E2E engine. Hard constraint (root CLAUDE.md):
/// only through <see cref="IGameVoiceReferenceService"/>, only after the opt-in (decision D2, switched off again at
/// the end), only the same NPC (a game-voice character), only in memory — every part runs inside an
/// <see cref="E2eAudioFileWatch"/> and fails when an audio file appeared under the install root, <c>pluginConfigs</c>
/// or <c>%TEMP%</c>. Every game-voice character edit is undone after its part: the edits file is snapshotted first
/// (<see cref="E2eGameVoiceEdits"/>) and written back byte for byte.
/// <list type="bullet">
/// <item><c>game-voice:engine-&lt;id&gt;</c> — reported from inside the engine loop (<see cref="RunOnEngineAsync"/>) while
/// that engine runs: <c>/health inline_reference</c> → availability (true → Available, else ServerUnsupported, e.g.
/// MOSS on PyTorch) → one line of the same NPC with the game voice resp. the voice pack.</item>
/// <item><c>game-voice:first-line</c> — two voiced NPCs without any index, one after the other: the first line waits for
/// the quick stage and must already speak with the game voice; quick and total ranking times into the report.</item>
/// <item><c>game-voice:seeds</c> — the seed characters' tokens per language and their names resolved as speakers
/// (<c>GameVoiceStage.Seeds.cs</c>).</item>
/// <item><c>game-voice:automatic-list</c> - an automatic speaker in the characters window, taken over, its token pick
/// list filter (<c>GameVoiceStage.Automatic.cs</c>).</item>
/// <item><c>game-voice:character</c> — the game-voice character of the NPC (an own one with its name when none
/// resolves): disabled → voice pack, enabled again → game voice.</item>
/// <item><c>game-voice:token</c> — the NPC's token ignored → voice pack; added to its character → game voice without
/// re-ranking; "Export for the repo" in the resource format.</item>
/// <item><c>game-voice:disguise</c> — a context name <c>E2E Disguise &lt;run&gt;</c> bound to the quest (or the patch) of a
/// real line of a voiced NPC: a speaker with that name and line resolves by context name to that NPC's tokens.</item>
/// </list>
/// </summary>
public sealed partial class GameVoiceStage : E2eStage
{
    public const string StageId = "game-voice";
    public const string PartPrefix = StageId + ":";
    public const string FirstLinePart = PartPrefix + "first-line";
    public const string CharacterPart = PartPrefix + "character";
    public const string TokenPart = PartPrefix + "token";
    public const string DisguisePart = PartPrefix + "disguise";

    /// <summary>The NPC the engine parts speak with (ranked once, by the first engine part).</summary>
    internal const string EngineNpcMark = "game-voice-engine-npc";

    /// <summary>The first-line NPCs (JSON), for the parts after it — also after a reload.</summary>
    internal const string FirstLineNpcsMark = "game-voice-first-line-npcs";

    /// <summary>
    /// <c>fromPatch</c> of the disguise context name when the line has no quest: 2.0, the first story patch, which every
    /// known story patch has reached (a token the story table cannot place, such as <c>00000</c>, never counts as reached).
    /// </summary>
    internal const string FirstStoryPatch = "02000";

    /// <summary>How long the Whisper refinement after a first line may take before its timing is missing from the report.</summary>
    internal static readonly TimeSpan RankWait = TimeSpan.FromMinutes(3);

    /// <summary>How long a character edit may take to reach the resolution (the speaker maps rebuild in the background).</summary>
    internal static readonly TimeSpan ResolveWait = TimeSpan.FromSeconds(30);

    private const string NoEditsBackup = "no plugin config dir wired: the game-voice character edits could not be put back";

    private static readonly EKEventId Event = new(0, TextSource.VoiceTest);

    private readonly Configuration _config;
    private readonly IGameVoiceReferenceService _gameVoice;
    private readonly IGameVoiceCharacterService _characters;
    private readonly IGameVoiceCharacterLookup _lookup;
    private readonly IStoryProgressService _story;
    private readonly E2eGameVoiceGeneration _lines;
    private readonly Func<CancellationToken, Task<EchokrauTtsHealthResponse?>> _health;
    private readonly Func<string?> _embeddedCharacters;
    private readonly string? _pluginConfigDir;
    private readonly Func<E2eRequest, IEnumerable<(string Label, string? Path)>> _watchRoots;
    private readonly TimeSpan _rankWait;
    private readonly TimeSpan _resolveWait;
    private readonly TimeSpan _poll;
    private readonly E2eUiDriver? _ui;
    private readonly E2eSelfReload? _reload;
    private readonly E2eEngineWait? _engineWait;
    private readonly INpcDataService? _npcData;
    private readonly IBackendService? _backend;
    private readonly IReadOnlyList<string> _seeds;
    private readonly IReadOnlyList<ClientLanguage> _seedLanguages;

    /// <param name="lookup">Resolution, tokens and npc rows of the game-voice characters (the reference service in the plugin).</param>
    /// <param name="story">Story context of the disguise part's line (quest or patch).</param>
    /// <param name="embeddedCharacters">The JSON of the embedded <c>Resources/GameVoiceCharacters.json</c> (format reference of the export).</param>
    /// <param name="pluginConfigDir">The plugin's config dir: its parent (<c>pluginConfigs</c>) is watched, the edits file lives in it.</param>
    /// <param name="watchRoots">Folders the file watch covers; null = install root, <c>pluginConfigs</c>, <c>%TEMP%</c>.</param>
    /// <param name="seeds">Characters the seeds part lists; null = <see cref="DefaultSeeds"/>.</param>
    /// <param name="seedLanguages">Languages the seeds part lists; null = <see cref="AllSeedLanguages"/>.</param>
    public GameVoiceStage(Configuration config, IGameVoiceReferenceService gameVoice, IGameVoiceCharacterService characters,
        IGameVoiceCharacterLookup lookup, IStoryProgressService story, E2eGameVoiceGeneration lines,
        Func<CancellationToken, Task<EchokrauTtsHealthResponse?>> health, Func<string?> embeddedCharacters, string? pluginConfigDir,
        TimeSpan? rankWait = null, TimeSpan? poll = null, Func<E2eRequest, IEnumerable<(string Label, string? Path)>>? watchRoots = null,
        E2eUiDriver? ui = null, E2eSelfReload? reload = null, E2eEngineWait? engineWait = null,
        INpcDataService? npcData = null, IBackendService? backend = null, TimeSpan? resolveWait = null,
        IReadOnlyList<string>? seeds = null, IReadOnlyList<ClientLanguage>? seedLanguages = null)
    {
        _seeds = seeds ?? DefaultSeeds;
        _seedLanguages = seedLanguages ?? AllSeedLanguages;
        _ui = ui;
        _reload = reload;
        _engineWait = engineWait;
        _npcData = npcData;
        _backend = backend;
        _config = config;
        _gameVoice = gameVoice;
        _characters = characters;
        _lookup = lookup;
        _story = story;
        _lines = lines;
        _health = health;
        _embeddedCharacters = embeddedCharacters;
        _pluginConfigDir = pluginConfigDir;
        _watchRoots = watchRoots ?? (r => E2eAudioFileWatch.RunRoots(r.InstallRoot, _pluginConfigDir));
        _rankWait = rankWait ?? RankWait;
        _resolveWait = resolveWait ?? ResolveWait;
        _poll = poll ?? TimeSpan.FromMilliseconds(250);
    }

    public override string Id => StageId;
    public override IReadOnlyList<string> Needs => [FirstTimeStage.StageId];

    public override string? UnmetNeed(E2eState state) => FirstUnmet(state, Needs) ?? EngineStage.ActiveEngineUnmet(state);

    // Two first lines with their Whisper refinement, nine more lines, the exports.
    public override TimeSpan Timeout => E2eGameVoiceGeneration.Timeout + _rankWait * 2 + TimeSpan.FromMinutes(20)
        + (_reload?.StageTimeout ?? TimeSpan.Zero) + UiStage.EngineReadyWait;

    /// <summary>Per engine of the loop: <c>game-voice:engine-qwen-0.6b</c>.</summary>
    public static string EnginePartId(string engineId) => PartPrefix + "engine-" + engineId.Trim().ToLowerInvariant();

    /// <summary>Whether the engine loop reports the per-engine parts: only when this stage belongs to the run.</summary>
    public static bool InRun(E2eRequest request) => request.Includes(StageId);

    private string? EditsPath => _pluginConfigDir == null ? null : E2eGameVoiceEdits.PathIn(_pluginConfigDir);

    public override async Task<SelfTestResult> RunAsync(E2eContext ctx, CancellationToken ct)
    {
        if (!ctx.State.ConfigIsE2e)
            return SelfTestResult.Skip("Only on an E2E config (after reset), never on the real one.");

        var outcomes = new List<(string Id, SelfTestOutcome Outcome)>();
        // Back from the after-reload part's own reload: check first, before anything asks the service.
        if (ctx.State.Marks.ContainsKey(AfterReloadMark) && _ui != null)
            await RunPartAsync(ctx, outcomes, AfterReloadPart, null, c => AfterReloadCheckAsync(ctx, c), ct).ConfigureAwait(false);

        // Left over from a run that unloaded mid-stage.
        E2eGameVoiceGeneration.RestoreOptIn(ctx, _config, _gameVoice);
        PutBackEdits(ctx, keepSnapshot: false);
        RemoveNpcEditCharacter(ctx);
        try
        {
            if (EditsPath is { } editsPath) E2eGameVoiceEdits.Snapshot(ctx, editsPath);
            E2eGameVoiceGeneration.EnableOptIn(ctx, _config, rankOnFirstLine: true);
            var availability = await _gameVoice.RefreshAvailabilityAsync(Event, ct).ConfigureAwait(false);
            var blocker = availability == GameVoiceAvailability.Available
                ? null
                : $"game voice is {availability} on {_config.EchokrauTts.TtsBackendArg} (needs an engine with inline_reference)";
            var noEdits = EditsPath == null ? NoEditsBackup : null;

            var first = await RunPartAsync(ctx, outcomes, FirstLinePart, blocker, c => Watched(ctx, FirstLineAsync, c), ct).ConfigureAwait(false);
            await RunPartAsync(ctx, outcomes, SeedsPart, blocker, c => Watched(ctx, SeedsAsync, c), ct).ConfigureAwait(false);
            var npcs = FirstLineNpcs(ctx);
            var needFirst = blocker ?? (first == SelfTestOutcome.Pass && npcs.Count >= 2 ? null : $"needs {FirstLinePart} ({E2eLogFormat.Kind(first)})");
            var needEdits = needFirst ?? noEdits;
            await RunEditPartAsync(ctx, outcomes, CharacterPart, needEdits, (x, c) => CharacterAsync(x, npcs[0], c), ct).ConfigureAwait(false);
            await RunEditPartAsync(ctx, outcomes, TokenPart, needEdits, (x, c) => TokenAsync(x, npcs[1], c), ct).ConfigureAwait(false);
            await RunEditPartAsync(ctx, outcomes, DisguisePart, blocker ?? noEdits, DisguiseAsync, ct).ConfigureAwait(false);
            await RunEditPartAsync(ctx, outcomes, AssignWindowPart, WindowBlocker(needEdits),
                (x, c) => AssignWindowAsync(x, npcs[1], c), ct).ConfigureAwait(false);
            await RunEditPartAsync(ctx, outcomes, NpcEditPart, WindowBlocker(needEdits),
                (x, c) => NpcEditAsync(x, npcs[0], c), ct).ConfigureAwait(false);
            await RunEditPartAsync(ctx, outcomes, AutomaticListPart, WindowBlocker(blocker ?? noEdits), AutomaticListAsync, ct)
                .ConfigureAwait(false);
            // Last: it reloads the plugin; the restarted stage checks first (top) and keeps the parts above.
            await RunPartAsync(ctx, outcomes, AfterReloadPart, WindowBlocker(blocker) ?? (_reload == null ? "no self-reload wired" : null),
                c => RequestAfterReloadAsync(ctx, c), ct).ConfigureAwait(false);
        }
        finally
        {
            // Also on a cancel: neither the file nor the in-memory set may keep an E2E edit.
            PutBackEdits(ctx, keepSnapshot: false);
            if (!ct.IsCancellationRequested) E2eGameVoiceGeneration.RestoreOptIn(ctx, _config, _gameVoice);
        }
        return FromParts(outcomes);
    }

    /// <summary>A part that edits game-voice characters: watched, and the edits file is put back after it (snapshot kept).</summary>
    private Task<SelfTestOutcome> RunEditPartAsync(E2eContext ctx, List<(string Id, SelfTestOutcome Outcome)> outcomes, string id,
        string? blocker, Func<E2eContext, CancellationToken, Task<SelfTestResult>> part, CancellationToken ct) =>
        RunPartAsync(ctx, outcomes, id, blocker, async c =>
        {
            try
            {
                return await Watched(ctx, part, c).ConfigureAwait(false);
            }
            finally
            {
                PutBackEdits(ctx, keepSnapshot: true);
            }
        }, ct);

    /// <summary>Writes the snapshot back and reloads the service; <paramref name="keepSnapshot"/> keeps it for the next part.</summary>
    private void PutBackEdits(E2eContext ctx, bool keepSnapshot)
    {
        if (EditsPath is not { } path) return;
        if (E2eGameVoiceEdits.Restore(ctx.State, path, _characters, keepSnapshot)) ctx.Save();
    }

    // ── per engine (called by the engine loop) ─────────────────────────────

    /// <summary>
    /// One engine of the loop, while it runs: <c>/health inline_reference</c> decides what the plugin must do
    /// (Available → the line speaks with the game voice; else ServerUnsupported → voice pack, game audio never sent).
    /// </summary>
    public async Task<SelfTestResult> RunOnEngineAsync(E2eContext ctx, string engineId, CancellationToken ct)
    {
        E2eGameVoiceGeneration.EnableOptIn(ctx, _config);
        try
        {
            return await Watched(ctx, async (x, c) =>
            {
                var health = await _health(c).ConfigureAwait(false);
                var expected = E2eGameVoiceChecks.ExpectedAvailability(health?.inline_reference);
                var actual = await _gameVoice.RefreshAvailabilityAsync(Event, c).ConfigureAwait(false);
                var inline = health == null ? "no /health" : $"inline_reference {health.inline_reference?.ToString().ToLowerInvariant() ?? "missing"}";
                if (actual != expected)
                    return SelfTestResult.Fail($"{engineId}: {inline}, availability {actual}, expected {expected}.");

                var (npc, rankDetail) = await EngineNpcAsync(x, c).ConfigureAwait(false);
                if (npc == null) return SelfTestResult.Fail($"{engineId}: {inline} -> {actual}; {rankDetail}");
                var line = await _lines.SpeakAsync(x, npc, c).ConfigureAwait(false);
                var want = actual == GameVoiceAvailability.Available ? ReferenceSource.GameVoice : ReferenceSource.VoicePack;
                var detail = $"{engineId}: {inline} -> {actual}; {npc}{rankDetail}: {E2eGameVoiceGeneration.Describe(line)}";
                return E2eGameVoiceGeneration.Mismatch(line, want, npc) is { } wrong
                    ? SelfTestResult.Fail($"{wrong} | {detail}")
                    : SelfTestResult.Pass(detail);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            if (!ct.IsCancellationRequested) E2eGameVoiceGeneration.RestoreOptIn(ctx, _config, _gameVoice);
        }
    }

    /// <summary>The engine parts' NPC: sampled and ranked by the first one, then only reused (index in the E2E DB).</summary>
    private async Task<(string? Npc, string Detail)> EngineNpcAsync(E2eContext ctx, CancellationToken ct)
    {
        if (ctx.State.Marks.GetValueOrDefault(EngineNpcMark) is { Length: > 0 } known) return (known, "");
        var npc = (await _gameVoice.SampleVoicedNpcsAsync(_lines.Language, 1, ct: ct).ConfigureAwait(false)).FirstOrDefault();
        if (npc == null) return (null, $"no voiced NPC with its own token in the text index ({_lines.Language})");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var stored = await _lines.RankAsync(npc.Name, ct).ConfigureAwait(false);
        if (stored == 0) return (null, $"ranking {npc.Name} stored no clip");
        ctx.State.Marks[EngineNpcMark] = npc.Name;
        ctx.Save();
        return (npc.Name, $" ({stored} clip(s) ranked in {watch.ElapsedMilliseconds} ms)");
    }

    // ── first line without index ───────────────────────────────────────────

    private async Task<SelfTestResult> FirstLineAsync(E2eContext ctx, CancellationToken ct)
    {
        var npcs = await _gameVoice.SampleVoicedNpcsAsync(_lines.Language, 2, unindexedOnly: true, ct).ConfigureAwait(false);
        if (npcs.Count < 2)
            return SelfTestResult.Fail($"Only {npcs.Count} voiced NPC(s) without an index found ({_lines.Language}).");
        ctx.State.Marks[FirstLineNpcsMark] = JsonSerializer.Serialize(npcs);
        ctx.Save();

        using var ranks = new E2eRankRecorder(_gameVoice);
        var problems = new List<string>();
        var details = new List<string>();
        foreach (var npc in npcs)
        {
            ctx.Progress($"first line of {npc.Name} ({npc.Token}, {npc.Lines} voiced line(s)) without an index");
            var line = await _lines.SpeakAsync(ctx, npc.Name, ct).ConfigureAwait(false);
            if (E2eGameVoiceGeneration.Mismatch(line, ReferenceSource.GameVoice, npc.Name) is { } wrong) problems.Add(wrong);
            var timing = await WaitForRankingAsync(ranks, npc.Token, ct).ConfigureAwait(false);
            if (timing == null) problems.Add($"{npc.Name}: no ranking of {npc.Token} finished within {_rankWait.TotalSeconds:0} s");
            details.Add($"{npc.Name} ({npc.Token}): {E2eGameVoiceGeneration.Describe(line)}; " +
                        (timing == null ? "ranking -" : DescribeRanking(timing)));
        }
        var detail = string.Join(" | ", details);
        return FromProblems(problems, detail);
    }

    /// <summary>The first finished ranking of <paramref name="token"/> (the line's quick stage + its Whisper refinement).</summary>
    private async Task<GameVoiceRankTiming?> WaitForRankingAsync(E2eRankRecorder ranks, string token, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + _rankWait;
        while (true)
        {
            if (ranks.For(token).FirstOrDefault() is { } t) return t;
            if (DateTime.UtcNow >= deadline) return null;
            await Task.Delay(_poll, ct).ConfigureAwait(false);
        }
    }

    internal static string DescribeRanking(GameVoiceRankTiming t) =>
        $"ranking quick {t.QuickMs} ms, total {t.TotalMs} ms{(t.WithAsr ? " (Whisper)" : " (no Whisper)")}, {t.Stored} clip(s)";

    private static List<GameVoiceSampleNpc> FirstLineNpcs(E2eContext ctx) => FirstLineNpcs(ctx.State);

    /// <summary>Every NPC a game-voice part of this run spoke with (engine parts + first-line).</summary>
    internal static IEnumerable<string> NpcsSpokenBy(E2eState state)
    {
        if (state.Marks.GetValueOrDefault(EngineNpcMark) is { Length: > 0 } engineNpc) yield return engineNpc;
        foreach (var npc in FirstLineNpcs(state)) yield return npc.Name;
    }

    private static List<GameVoiceSampleNpc> FirstLineNpcs(E2eState state)
    {
        if (state.Marks.GetValueOrDefault(FirstLineNpcsMark) is not { Length: > 0 } json) return new();
        try { return JsonSerializer.Deserialize<List<GameVoiceSampleNpc>>(json) ?? new(); }
        catch (JsonException) { return new(); }
    }

    // ── resolution helpers ─────────────────────────────────────────────────

    private GameVoiceSpeaker Speaker(string name, string? lineText = null) => new(0, name, 0, _lines.Language, lineText);

    /// <summary>
    /// Asks the resolution until <paramref name="want"/> holds or the resolve wait passed (an edit reaches the speaker
    /// maps through a background rebuild); returns the last answer.
    /// </summary>
    private async Task<GameVoiceSpeakerResolution> WaitForResolutionAsync(GameVoiceSpeaker speaker,
        Func<GameVoiceSpeakerResolution, bool> want, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + _resolveWait;
        while (true)
        {
            var resolution = await _lookup.ResolveAsync(speaker, ct).ConfigureAwait(false);
            if (want(resolution) || DateTime.UtcNow >= deadline) return resolution;
            await Task.Delay(_poll, ct).ConfigureAwait(false);
        }
    }

    internal static string Describe(GameVoiceSpeakerResolution r) =>
        $"{r.Source}{(r.CharacterId == null ? "" : " " + r.CharacterId)} [{string.Join(", ", r.Tokens)}]";

    /// <summary>The character the NPC resolves to, else a new own one carrying its name (its id, or an error).</summary>
    private async Task<(string? Id, string? Error)> CharacterOfAsync(GameVoiceSampleNpc npc, CancellationToken ct)
    {
        var resolution = await _lookup.ResolveAsync(Speaker(npc.Name), ct).ConfigureAwait(false);
        if (resolution.CharacterId != null) return (resolution.CharacterId, null);
        var created = _characters.Apply(GameVoiceCharacterOp.Create(npc.EnglishName));
        if (created.CreatedId is not { } id) return (null, $"Create '{npc.EnglishName}': {created.Error}");
        var named = _characters.Apply(GameVoiceCharacterOp.AddName(id, npc.Name));
        return named.Success ? (id, null) : (null, $"AddName '{npc.Name}' to {id}: {named.Error}");
    }

    /// <summary>One op, its effect on the resolution, then one line; every mismatch goes to <paramref name="problems"/>.</summary>
    private async Task EditStepAsync(E2eContext ctx, GameVoiceSampleNpc npc, string label, GameVoiceCharacterOp op,
        Func<GameVoiceSpeakerResolution, bool> want, string expected, ReferenceSource source,
        List<string> problems, List<string> details, CancellationToken ct)
    {
        var applied = _characters.Apply(op);
        if (!applied.Success)
        {
            problems.Add($"{label}: {op.Kind} refused ({applied.Error})");
            return;
        }
        var resolution = await WaitForResolutionAsync(Speaker(npc.Name), want, ct).ConfigureAwait(false);
        if (!want(resolution)) problems.Add($"{label}: resolved {Describe(resolution)}, expected {expected}");
        var line = await _lines.SpeakAsync(ctx, npc.Name, ct).ConfigureAwait(false);
        if (E2eGameVoiceGeneration.Mismatch(line, source, label) is { } wrong) problems.Add(wrong);
        details.Add($"{label} -> {Describe(resolution)}, {E2eGameVoiceGeneration.Describe(line)}");
    }

    // ── character: disabled / enabled ──────────────────────────────────────

    private async Task<SelfTestResult> CharacterAsync(E2eContext ctx, GameVoiceSampleNpc npc, CancellationToken ct)
    {
        var token = VoiceExtractKey.Normalize(npc.Token);
        var (id, error) = await CharacterOfAsync(npc, ct).ConfigureAwait(false);
        if (id == null) return SelfTestResult.Fail(error!);

        var problems = new List<string>();
        var details = new List<string>();
        await EditStepAsync(ctx, npc, "disabled", GameVoiceCharacterOp.SetDisabled(id, true),
            r => r.Source == GameVoiceResolutionSource.Disabled, "Disabled", ReferenceSource.VoicePack, problems, details, ct).ConfigureAwait(false);
        await EditStepAsync(ctx, npc, "enabled", GameVoiceCharacterOp.SetDisabled(id, false),
            r => r.CharacterId == id && r.Tokens.Contains(token), $"{id} with {token}", ReferenceSource.GameVoice, problems, details, ct).ConfigureAwait(false);
        return FromProblems(problems, $"{npc.Name} ({id}): {string.Join(", ", details)}");
    }

    // ── token: ignored / added + export ────────────────────────────────────

    private async Task<SelfTestResult> TokenAsync(E2eContext ctx, GameVoiceSampleNpc npc, CancellationToken ct)
    {
        var token = VoiceExtractKey.Normalize(npc.Token);
        var problems = new List<string>();
        var details = new List<string>();
        using var ranks = new E2eRankRecorder(_gameVoice);

        await EditStepAsync(ctx, npc, $"{token} ignored", GameVoiceCharacterOp.IgnoreToken(token),
            r => !r.Tokens.Contains(token), $"no {token}", ReferenceSource.VoicePack, problems, details, ct).ConfigureAwait(false);
        var unignored = _characters.Apply(GameVoiceCharacterOp.UnignoreToken(token));
        if (!unignored.Success) problems.Add($"UnignoreToken {token} refused ({unignored.Error})");

        var (id, error) = await CharacterOfAsync(npc, ct).ConfigureAwait(false);
        if (id == null) return SelfTestResult.Fail($"{error} | {string.Join(", ", details)}");
        await EditStepAsync(ctx, npc, $"{token} -> {id}", GameVoiceCharacterOp.AddToken(id, token),
            r => r.CharacterId == id && r.Tokens.Contains(token), $"{id} with {token}", ReferenceSource.GameVoice, problems, details, ct).ConfigureAwait(false);
        // The index is per token: a mapping change must not rank again (§11.5 "Wirkung").
        if (ranks.Timings.Count > 0)
            problems.Add($"character change ranked again: {string.Join(", ", ranks.Timings.Select(t => t.Token))}");

        var path = Path.Combine(GameVoiceReferenceService.HarvestDirectoryOf(_config), GameVoiceReferenceService.CharacterRepoExportFile);
        var existed = File.Exists(path);
        try
        {
            var exported = _characters.ExportForRepo(path);
            if (_embeddedCharacters() is not { } embedded) problems.Add("embedded GameVoiceCharacters.json unreadable");
            else
            {
                var (exportProblems, exportDetail) = E2eGameVoiceChecks.JudgeCharacterExport(File.ReadAllText(path), embedded, token, id);
                problems.AddRange(exportProblems);
                details.Add($"{exportDetail} (returned {exported.Characters.Count})");
            }
        }
        finally
        {
            if (!existed && File.Exists(path)) File.Delete(path);
        }
        return FromProblems(problems, $"{npc.Name} ({token}): {string.Join(", ", details)}");
    }

    // ── disguise: a context name ───────────────────────────────────────────

    /// <summary>What the disguise part adds: to an existing character, or to a new own one named <see cref="DisplayName"/>.</summary>
    /// <param name="CharacterId">The character that already has the NPC's name or one of its ids; null = create one.</param>
    /// <param name="NpcIds">Ids of a new character: the NPC's rows, all with its one English name.</param>
    /// <param name="Token">Explicit token of a new character without ids (none of its rows was found).</param>
    internal sealed record DisguisePlan(string? CharacterId, string DisplayName, IReadOnlyList<uint> NpcIds, string? Token,
        GameVoiceCharacterContextName ContextName)
    {
        public IReadOnlyList<GameVoiceCharacterOp> OpsFor(string characterId)
        {
            var ops = NpcIds.Select(i => GameVoiceCharacterOp.AddNpcId(characterId, i)).ToList();
            if (Token != null) ops.Add(GameVoiceCharacterOp.AddToken(characterId, Token));
            ops.Add(GameVoiceCharacterOp.AddContextName(characterId, ContextName));
            return ops;
        }
    }

    /// <summary>
    /// The disguise context name: bound to the line's quest when the story context names one, else to
    /// <see cref="FirstStoryPatch"/> onwards; null when the line has no usable context (no match possible).
    /// </summary>
    internal static GameVoiceCharacterContextName? DisguiseContextName(string name, string languageCode, StoryContext? context)
    {
        if (GameVoiceCharacterListView.IsQuestContext(context))
            return new GameVoiceCharacterContextName { Name = name, Language = languageCode, QuestIds = new List<uint> { context!.QuestId } };
        if (context is not { PatchKey.Length: > 0 }) return null;
        return new GameVoiceCharacterContextName { Name = name, Language = languageCode, FromPatch = FirstStoryPatch };
    }

    /// <summary>
    /// Where the context name goes: the active character owning one of the NPC's ids or its (client or English) name,
    /// else a new own character with the NPC's rows (<paramref name="rows"/> filtered to its exact name and English name).
    /// </summary>
    internal static DisguisePlan PlanDisguise(GameVoiceCharacterSet set, GameVoiceSampleNpc npc, IEnumerable<GameVoiceNpcInfo> rows,
        GameVoiceCharacterContextName contextName)
    {
        var name = VoiceExtractKey.Normalize(npc.Name);
        var english = VoiceExtractKey.Normalize(npc.EnglishName);
        var ids = rows
            .Where(r => VoiceExtractKey.Normalize(r.Name) == name && VoiceExtractKey.Normalize(r.EnglishName) == english)
            .Select(r => r.NpcId).Distinct().OrderBy(i => i).ToList();
        var owner = ids.SelectMany(set.ByNpcId).Concat(set.ByName(npc.Name)).Concat(set.ByName(npc.EnglishName))
            .Where(h => !h.Conflicted && h.Character.IsActive)
            .Select(h => h.Character.Id)
            .FirstOrDefault();
        return owner != null
            ? new DisguisePlan(owner, "", Array.Empty<uint>(), null, contextName)
            : new DisguisePlan(null, npc.EnglishName, ids, ids.Count == 0 ? VoiceExtractKey.Normalize(npc.Token) : null, contextName);
    }

    private async Task<SelfTestResult> DisguiseAsync(E2eContext ctx, CancellationToken ct)
    {
        var language = _lines.Language;
        var npc = (await _gameVoice.SampleVoicedNpcsAsync(language, 1, ct: ct).ConfigureAwait(false)).FirstOrDefault();
        if (npc == null) return SelfTestResult.Fail($"No voiced NPC with its own token in the text index ({language}).");
        var token = VoiceExtractKey.Normalize(npc.Token);
        var info = (await _lookup.GetTokensAsync(language, ct).ConfigureAwait(false)).FirstOrDefault(t => t.Token == token);
        if (info?.SampleTexts.FirstOrDefault() is not { Length: > 0 } text)
            return SelfTestResult.Fail($"{npc.Name}: the token list has no line text of {token}.");

        var story = _story.ContextFor(text, language);
        var name = $"E2E Disguise {ctx.State.Id}";
        if (DisguiseContextName(name, GameVoiceCharacterResolver.LanguageCode(language), story) is not { } contextName)
            return SelfTestResult.Skip($"{npc.Name}: the line \"{text}\" has no story context ({story?.ToString() ?? "none"}), no context name can match it.");

        var plan = PlanDisguise(_characters.Current, npc, _lookup.SearchNpcs(npc.Name, language, 500), contextName);
        var id = plan.CharacterId;
        if (id == null)
        {
            var created = _characters.Apply(GameVoiceCharacterOp.Create(plan.DisplayName));
            if (created.CreatedId is not { } createdId) return SelfTestResult.Fail($"Create '{plan.DisplayName}': {created.Error}");
            id = createdId;
        }
        var problems = new List<string>();
        foreach (var op in plan.OpsFor(id))
            if (_characters.Apply(op) is { Success: false } refused) problems.Add($"{op.Kind} on {id} refused ({refused.Error})");

        bool Matches(GameVoiceSpeakerResolution r) =>
            r.Source == GameVoiceResolutionSource.ContextName && r.CharacterId == id && r.Tokens.Contains(token);
        var resolution = await WaitForResolutionAsync(Speaker(name, text), Matches, ct).ConfigureAwait(false);
        if (!Matches(resolution)) problems.Add($"'{name}' with the line resolved {Describe(resolution)}, expected ContextName {id} with {token}");
        var tokens = await _lookup.TokensOfCharacterAsync(id, language, ct).ConfigureAwait(false);
        if (!resolution.Tokens.OrderBy(t => t, StringComparer.Ordinal).SequenceEqual(tokens.OrderBy(t => t, StringComparer.Ordinal), StringComparer.Ordinal))
            problems.Add($"'{name}' got [{string.Join(", ", resolution.Tokens)}], {id} has [{string.Join(", ", tokens)}]");
        // Without a line the player's progress is the context: a quest-bound name never matches, a patch-bound one may.
        var bare = await _lookup.ResolveAsync(Speaker(name), ct).ConfigureAwait(false);
        var bareExpected = GameVoiceCharacterResolver.ContextMatches(contextName, _story.ContextFor(null, language), _story.IsReached);
        if (bare.Source == GameVoiceResolutionSource.ContextName != bareExpected)
            problems.Add($"'{name}' without a line resolved {Describe(bare)}, expected {(bareExpected ? "ContextName " + id : "no context-name match")}");

        var condition = contextName.QuestIds.Count > 0 ? $"quest {contextName.QuestIds[0]}" : $"from {contextName.FromPatch}";
        var where = plan.CharacterId != null ? $"added to {id}" : $"new {id} with {plan.NpcIds.Count} npc id(s)";
        return FromProblems(problems, $"{npc.Name} ({token}), line context {story}, '{name}' {condition} {where}: " +
                                      $"{Describe(resolution)}; without a line {Describe(bare)}");
    }

    // ── file watch ─────────────────────────────────────────────────────────

    /// <summary>Runs <paramref name="part"/> inside an <see cref="E2eAudioFileWatch"/>: an audio file on disk fails it.</summary>
    private Task<SelfTestResult> Watched(E2eContext ctx, Func<E2eContext, CancellationToken, Task<SelfTestResult>> part,
        CancellationToken ct) =>
        E2eAudioFileWatch.RunAsync(_watchRoots(ctx.Request), () => part(ctx, ct));
}
