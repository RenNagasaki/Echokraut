using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game;
using Echokraut.DataClasses;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Echokraut.Helper.Functional.GameVoice;
using Echokraut.Services;
using Echokraut.Services.SelfTest;
using Echokraut.Services.SelfTest.E2e;
using Echokraut.Services.SelfTest.E2e.Stages;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Services;
using Moq;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

/// <summary>
/// <see cref="GameVoiceStage"/> against a real <see cref="GameVoiceCharacterService"/> (embedded base, edits file in a
/// temp config dir) and a lookup that resolves like the plugin: the pure <see cref="GameVoiceCharacterResolver"/> over
/// the current set, tokens of a small NPC world. A line speaks with the game voice exactly when the resolution has tokens.
/// </summary>
public sealed class GameVoiceStageTests : IDisposable
{
    private sealed record WorldNpc(string Name, string Token, uint Id, string Text);

    // Thancred and Urianger are in no base character; Y'shtola is the base character "yshtola" (name only).
    private static readonly WorldNpc[] World =
    [
        new("Thancred", "thancred", 1001, "A line Thancred speaks."),
        new("Urianger", "urianger", 1002, "A line Urianger speaks."),
        new("Y'shtola", "yshtola", 1003, "A line Y'shtola speaks."),
    ];

    private static readonly GameVoiceSampleNpc Yshtola = new("Y'shtola", "yshtola", "Y'shtola", 300);
    private static readonly GameVoiceSampleNpc Thancred = new("Thancred", "thancred", "Thancred", 200);
    private static readonly GameVoiceSampleNpc Urianger = new("Urianger", "urianger", "Urianger", 150);

    private readonly GameVoiceLineRig _rig = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ek-gv-stage-" + Guid.NewGuid().ToString("N"));
    private readonly string _configDir;
    private readonly GameVoiceCharacterService _characters;
    private readonly Mock<IGameVoiceCharacterLookup> _lookup = new();
    private readonly Mock<IStoryProgressService> _story = new();
    private readonly Configuration _config = new() { BackendSelection = TTSBackends.EchokrauTTS, SaveToLocal = true };
    private EchokrauTtsHealthResponse? _health = new() { inline_reference = true };
    private GameVoiceAvailability _availability = GameVoiceAvailability.Available;
    private StoryContext? _lineContext = new("T_VER610", StoryContextSource.LineQuest, 70001);
    // What the plugin's story context says without a line text: the player's progress.
    private StoryContext? _bareContext = new("T_VER710", StoryContextSource.Progress);
    private bool _pluginHasContextNames = true;
    private Func<GameVoiceCharacterSet, Exception?> _resolveFault = _ => null;
    private int _ranks;

    public GameVoiceStageTests()
    {
        Directory.CreateDirectory(_root);
        _configDir = Path.Combine(_root, "config");
        Directory.CreateDirectory(_configDir);
        Directory.CreateDirectory(Path.Combine(_root, "install"));
        _config.LocalSaveLocation = Path.Combine(_root, "saves");
        _characters = new GameVoiceCharacterService(new Mock<ILogService>().Object, _configDir, null, null);

        _rig.GameVoice.Setup(g => g.RefreshAvailabilityAsync(It.IsAny<EKEventId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _availability);
        _rig.GameVoice.Setup(g => g.SampleVoicedNpcsAsync(ClientLanguage.English, 1, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { Yshtola });
        _rig.GameVoice.Setup(g => g.SampleVoicedNpcsAsync(ClientLanguage.English, 2, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { Thancred, Urianger });
        _rig.GameVoice.Setup(g => g.RankAsync(It.IsAny<GameVoiceSpeaker>(), It.IsAny<EKEventId>(), It.IsAny<CancellationToken>()))
            .Callback(() => _ranks++).ReturnsAsync(3);

        _lookup.Setup(l => l.ResolveAsync(It.IsAny<GameVoiceSpeaker>(), It.IsAny<CancellationToken>()))
            .Returns((GameVoiceSpeaker s, CancellationToken _) => _resolveFault(_characters.Current) is { } fault
                ? Task.FromException<GameVoiceSpeakerResolution>(fault)
                : Task.FromResult(Resolve(s)));
        _lookup.Setup(l => l.TokensOfCharacterAsync(It.IsAny<string>(), ClientLanguage.English, It.IsAny<CancellationToken>()))
            .Returns((string id, ClientLanguage _, CancellationToken _) => Task.FromResult(TokensOf(_characters.Current, id)));
        _lookup.Setup(l => l.GetTokensAsync(ClientLanguage.English, It.IsAny<CancellationToken>()))
            .ReturnsAsync(World.Select(n => new GameVoiceTokenInfo(n.Token, 3, [n.Text], null, null, n.Name, false, null)).ToList());
        _lookup.Setup(l => l.SearchNpcs(It.IsAny<string>(), ClientLanguage.English, It.IsAny<int>()))
            .Returns((string q, ClientLanguage _, int _) =>
                World.Where(n => n.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Select(n => new GameVoiceNpcInfo(n.Id, n.Name, n.Name)).ToList());
        _story.Setup(s => s.ContextFor(It.IsAny<string?>(), ClientLanguage.English))
            .Returns((string? line, ClientLanguage _) => line == null ? _bareContext : _lineContext);
        _story.Setup(s => s.IsReached(It.IsAny<string>(), It.IsAny<string>())).Returns(true);

        _rig.GeneratedWith = name => _availability == GameVoiceAvailability.Available
                                     && Resolve(new GameVoiceSpeaker(0, name, 0, ClientLanguage.English)).Tokens.Count > 0
            ? ReferenceSource.GameVoice
            : ReferenceSource.VoicePack;
    }

    public void Dispose()
    {
        _rig.Dispose();
        _characters.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string EditsPath => Path.Combine(_configDir, GameVoiceCharacterService.EditsFile);

    private static string EmbeddedJson()
    {
        using var stream = typeof(GameVoiceCharacterService).Assembly.GetManifestResourceStream(GameVoiceCharacterService.EmbeddedResource)!;
        return new StreamReader(stream).ReadToEnd();
    }

    private GameVoiceStage Stage(string? embedded = null, string? configDir = "") => new(_config, _rig.GameVoice.Object, _characters,
        _lookup.Object, _story.Object, _rig.Generation(), _ => Task.FromResult(_health), () => embedded ?? EmbeddedJson(),
        pluginConfigDir: configDir == "" ? _configDir : configDir,
        rankWait: TimeSpan.FromMilliseconds(200), poll: TimeSpan.FromMilliseconds(5),
        watchRoots: _ => [("<install>", Path.Combine(_root, "install"))], resolveWait: TimeSpan.FromMilliseconds(200),
        seeds: _seeds, seedLanguages: [ClientLanguage.English], ui: _ui);

    private E2eUiDriver? _ui;

    private string[] _seeds = ["yshtola"];

    private SelfTestOutcome? Part(string id) => _rig.State.ResultOf(id)?.Outcome;
    private string Detail(string id) => _rig.State.ResultOf(id)!.Detail;

    // ── the plugin's resolution, small ─────────────────────────────────────

    private GameVoiceSpeakerResolution Resolve(GameVoiceSpeaker s)
    {
        var set = _characters.Current;
        var npc = World.FirstOrDefault(n => n.Name == s.Name);
        uint[] ids = npc == null ? [] : [npc.Id];
        var context = new Lazy<StoryContext?>(() => _pluginHasContextNames ? _story.Object.ContextFor(s.LineText, s.Language) : null);
        var match = GameVoiceCharacterResolver.Resolve(set, s.Name, s.Language, ids, [s.Name], context, _story.Object.IsReached);
        return match.Source switch
        {
            GameVoiceResolutionSource.NpcId or GameVoiceResolutionSource.Name or GameVoiceResolutionSource.ContextName =>
                new(match.CharacterId, match.Source, TokensOf(set, match.CharacterId!)),
            GameVoiceResolutionSource.None when npc != null && IsFree(set, npc) =>
                new(null, GameVoiceResolutionSource.Automatic, [npc.Token]),
            _ => new(match.CharacterId, match.Source, []),
        };
    }

    /// <summary>Explicit tokens plus the tokens of the world NPCs its names or ids carry; none explicit elsewhere or ignored.</summary>
    private static IReadOnlyList<string> TokensOf(GameVoiceCharacterSet set, string id)
    {
        var names = set.UsableNamesOf(id).Select(VoiceExtractKey.Normalize).ToHashSet();
        var ids = set.UsableNpcIdsOf(id).ToHashSet();
        var derived = World.Where(n => names.Contains(VoiceExtractKey.Normalize(n.Name)) || ids.Contains(n.Id))
            .Select(n => n.Token)
            .Where(t => set.ByToken(t).All(h => h.Character.Id == id));
        return set.UsableTokensOf(id).Concat(derived).Distinct().Where(t => !set.IsIgnoredToken(t)).ToList();
    }

    private static bool IsFree(GameVoiceCharacterSet set, WorldNpc npc) =>
        !set.IsIgnoredToken(npc.Token) && set.ByToken(npc.Token).Count == 0
        && !set.Characters.Any(c => c.IsActive && TokensOf(set, c.Id).Contains(npc.Token));

    private void RaiseRankingWhenSpoken(params string[] tokens)
    {
        // Only the first line of an NPC without index ranks it (the live quick stage + Whisper).
        var inner = _rig.GeneratedWith;
        var ranked = new HashSet<string>();
        _rig.GeneratedWith = name =>
        {
            var token = VoiceExtractKey.Normalize(name);
            if (tokens.Contains(token) && ranked.Add(token))
                _rig.GameVoice.Raise(g => g.PairRanked += null,
                    new GameVoiceRankTiming(ClientLanguage.English, token, "", 120, 2400, 3, true));
            return inner(name);
        };
    }

    /// <summary>A user edit from before the run; returns the file's bytes.</summary>
    private byte[] UserEdit()
    {
        _characters.Apply(GameVoiceCharacterOp.SetDisplayName("lyse", "Lyse (mine)"));
        return File.ReadAllBytes(EditsPath);
    }

    private void AssertEditsAre(byte[] original)
    {
        Assert.Equal(original, File.ReadAllBytes(EditsPath));
        Assert.Equal("Lyse (mine)", _characters.Current.Find("lyse")!.DisplayName);
        Assert.Empty(_characters.Current.Characters.Where(c => c.Origin == GameVoiceCharacterOrigin.Own));
        Assert.Empty(_characters.Current.IgnoredTokens);
        Assert.False(_rig.State.Marks.ContainsKey(E2eGameVoiceEdits.BackupMark));
    }

    // ── per engine ──

    [Fact]
    public async Task Engine_InlineReference_SpeaksWithTheGameVoice_RanksOnce_AndSwitchesTheOptInOffAgain()
    {
        var stage = Stage();
        var first = await stage.RunOnEngineAsync(_rig.Ctx(), "qwen-0.6b", GameVoiceLineRig.Deadline());
        var second = await stage.RunOnEngineAsync(_rig.Ctx(), "pocket", GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Pass, first.Outcome);
        Assert.Equal(SelfTestOutcome.Pass, second.Outcome);
        Assert.Contains("GameVoice", second.Detail);
        Assert.Equal(1, _ranks);
        Assert.Equal(new[] { "Y'shtola", "Y'shtola" }, _rig.Sent);
        Assert.False(_config.GameVoiceReferenceEnabled);
        Assert.Empty(_rig.State.TouchedOptions);
    }

    [Fact]
    public async Task Engine_WithoutInlineReference_MustBeUnsupported_AndSpeakWithTheVoicePack()
    {
        _health = new EchokrauTtsHealthResponse { inline_reference = false };
        _availability = GameVoiceAvailability.ServerUnsupported;

        var r = await Stage().RunOnEngineAsync(_rig.Ctx(), "moss", GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Contains("inline_reference false -> ServerUnsupported", r.Detail);
    }

    [Fact]
    public async Task Engine_WithoutInlineReference_ButAvailable_Fails()
    {
        _health = new EchokrauTtsHealthResponse { inline_reference = null };

        var r = await Stage().RunOnEngineAsync(_rig.Ctx(), "moss", GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("expected ServerUnsupported", r.Detail);
        Assert.Empty(_rig.Sent);
    }

    [Fact]
    public async Task Engine_UnsupportedButTheLineCarriesTheGameVoice_Fails()
    {
        _health = new EchokrauTtsHealthResponse { inline_reference = false };
        _availability = GameVoiceAvailability.ServerUnsupported;
        _rig.GeneratedWith = _ => ReferenceSource.GameVoice;

        var r = await Stage().RunOnEngineAsync(_rig.Ctx(), "moss", GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains("spoken with GameVoice, expected VoicePack", r.Detail);
    }

    [Fact]
    public async Task Engine_AudioFileWrittenDuringThePart_Fails_WithTheLabelledPath()
    {
        var install = Path.Combine(_root, "install");
        Directory.CreateDirectory(install);
        var inner = _rig.GeneratedWith;
        _rig.GeneratedWith = name =>
        {
            File.WriteAllBytes(Path.Combine(install, "ref.wav"), [1, 2, 3]);
            return inner(name);
        };

        var r = await Stage().RunOnEngineAsync(_rig.Ctx(), "f5", GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Fail, r.Outcome);
        Assert.Contains(Path.Combine("<install>", "ref.wav").Replace(Path.DirectorySeparatorChar, '\\'), r.Detail.Replace('/', '\\'));
    }

    // ── stage ──

    [Fact]
    public async Task Stage_OnAnEngineWithoutGameVoice_SkipsEveryPart_AndLeavesNoSnapshot()
    {
        _availability = GameVoiceAvailability.ServerUnsupported;

        var r = await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        Assert.All(new[] { GameVoiceStage.FirstLinePart, GameVoiceStage.SeedsPart, GameVoiceStage.CharacterPart, GameVoiceStage.TokenPart, GameVoiceStage.DisguisePart },
            id => Assert.Equal(SelfTestOutcome.Skipped, Part(id)));
        Assert.Empty(_rig.Sent);
        Assert.False(File.Exists(EditsPath));
        Assert.False(_rig.State.Marks.ContainsKey(E2eGameVoiceEdits.BackupMark));
    }

    [Fact]
    public async Task Stage_RealConfig_IsSkipped()
    {
        _rig.State.ConfigIsE2e = false;
        var r = await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());
        Assert.Equal(SelfTestOutcome.Skipped, r.Outcome);
        _rig.GameVoice.Verify(g => g.RefreshAvailabilityAsync(It.IsAny<EKEventId>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Stage_AllParts_Pass_AndPutTheEditsFileBackByteForByte()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");
        var original = UserEdit();

        var r = await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.Contains("ranking quick 120 ms, total 2400 ms (Whisper)", Detail(GameVoiceStage.FirstLinePart));
        // first-line 2, character 2 (Thancred disabled/enabled), token 2 (Urianger ignored/added)
        Assert.Equal(new[] { "Thancred", "Urianger", "Thancred", "Thancred", "Urianger", "Urianger" }, _rig.Sent);
        Assert.Contains("disabled -> Disabled u-thancred [], VoicePack", Detail(GameVoiceStage.CharacterPart));
        Assert.Contains("enabled -> Name u-thancred [thancred], GameVoice", Detail(GameVoiceStage.CharacterPart));
        Assert.Contains("urianger -> urianger", Detail(GameVoiceStage.TokenPart));
        Assert.Contains("'E2E Disguise r1' quest 70001 added to yshtola: ContextName yshtola [yshtola]; without a line None []",
            Detail(GameVoiceStage.DisguisePart));
        AssertEditsAre(original);
        Assert.False(File.Exists(Path.Combine(_config.LocalSaveLocation, "harvest", GameVoiceReferenceService.CharacterRepoExportFile)));
        Assert.False(_config.GameVoiceReferenceEnabled);
        Assert.Empty(_rig.State.TouchedOptions);
    }

    [Fact]
    public async Task Stage_WithoutAnEditsFileBefore_LeavesNone()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");

        var r = await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Pass, r.Outcome);
        Assert.False(File.Exists(EditsPath));
        Assert.Null(_characters.Current.Find("u-thancred"));
        Assert.Null(_characters.Current.Find("yshtola")!.ContextNames.FirstOrDefault());
    }

    [Fact]
    public async Task Stage_WithoutAConfigDir_SkipsTheEditingParts()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");

        await Stage(configDir: null).RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Pass, Part(GameVoiceStage.FirstLinePart));
        Assert.All(new[] { GameVoiceStage.CharacterPart, GameVoiceStage.TokenPart, GameVoiceStage.DisguisePart },
            id => Assert.Contains("could not be put back", Detail(id)));
        Assert.False(File.Exists(EditsPath));
    }

    [Fact]
    public async Task Part_ThatThrowsAfterAnEdit_Fails_AndTheEditsFileIsPutBack()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");
        var original = UserEdit();
        _resolveFault = set => set.Characters.Any(c => c.Disabled) ? new InvalidOperationException("resolver broke") : null;

        await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Fail, Part(GameVoiceStage.CharacterPart));
        Assert.Contains("resolver broke", Detail(GameVoiceStage.CharacterPart));
        AssertEditsAre(original);
    }

    [Fact]
    public async Task RunCancelledAfterAnEdit_StillPutsTheEditsFileBack()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");
        var original = UserEdit();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _resolveFault = set =>
        {
            if (!set.Characters.Any(c => c.Disabled)) return null;
            cts.Cancel();
            return new OperationCanceledException(cts.Token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Stage().RunAsync(_rig.Ctx(), cts.Token));

        AssertEditsAre(original);
    }

    [Fact]
    public async Task SnapshotLeftByAnUnloadedRun_IsTheOneWrittenBack()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");
        var original = UserEdit();
        // The earlier run snapshotted, edited and unloaded before it could put the file back.
        E2eGameVoiceEdits.Snapshot(_rig.Ctx(), EditsPath);
        _characters.Apply(GameVoiceCharacterOp.IgnoreToken("leftover"));

        await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        AssertEditsAre(original);
    }

    [Fact]
    public async Task Character_DisabledIgnoredByThePlugin_Fails()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");
        var correct = _rig.GeneratedWith;
        var thancred = 0;
        _rig.GeneratedWith = name => name == "Thancred" && ++thancred > 1 ? ReferenceSource.GameVoice : correct(name);

        await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Fail, Part(GameVoiceStage.CharacterPart));
        Assert.Contains("disabled: spoken with GameVoice, expected VoicePack", Detail(GameVoiceStage.CharacterPart));
    }

    [Fact]
    public async Task Token_ThatRanksAgain_Fails()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");
        var inner = _rig.GeneratedWith;
        var urianger = 0;
        _rig.GeneratedWith = name =>
        {
            // The first-line already timed Urianger; any later line that ranks again is a re-rank.
            if (name == "Urianger" && ++urianger > 1)
                _rig.GameVoice.Raise(g => g.PairRanked += null, new GameVoiceRankTiming(ClientLanguage.English, "urianger", "", 1, 2, 3, true));
            return inner(name);
        };

        await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Fail, Part(GameVoiceStage.TokenPart));
        Assert.Contains("character change ranked again: urianger", Detail(GameVoiceStage.TokenPart));
    }

    [Fact]
    public async Task Token_ExportMissingAResourceCharacter_Fails()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");

        await Stage("""{ "version": 1, "characters": [ { "id": "not-in-the-build" } ] }""").RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Fail, Part(GameVoiceStage.TokenPart));
        Assert.Contains("resource character(s) missing from the export: not-in-the-build", Detail(GameVoiceStage.TokenPart));
    }

    [Fact]
    public async Task Disguise_LineWithoutStoryContext_IsSkipped()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");
        _lineContext = new StoryContext("", StoryContextSource.Progress);

        await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Skipped, Part(GameVoiceStage.DisguisePart));
        Assert.Contains("has no story context", Detail(GameVoiceStage.DisguisePart));
    }

    [Fact]
    public async Task Disguise_PatchBoundName_ResolvesWithoutALineThroughTheProgress_AndPasses()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");
        _lineContext = new StoryContext("T_VER610", StoryContextSource.Progress);

        await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Pass, Part(GameVoiceStage.DisguisePart));
        Assert.Contains("'E2E Disguise r1' from 02000 added to yshtola: ContextName yshtola [yshtola]; without a line ContextName yshtola [yshtola]",
            Detail(GameVoiceStage.DisguisePart));
    }

    [Fact]
    public async Task Disguise_PatchBoundName_WithoutAnyProgress_ExpectsNoMatchWithoutALine()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");
        _lineContext = new StoryContext("T_VER610", StoryContextSource.Progress);
        _bareContext = null;

        await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Pass, Part(GameVoiceStage.DisguisePart));
        Assert.Contains("without a line None []", Detail(GameVoiceStage.DisguisePart));
    }

    [Fact]
    public async Task Disguise_PluginWithoutContextNames_Fails()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");
        _lineContext = new StoryContext("T_VER610", StoryContextSource.Progress);
        _pluginHasContextNames = false;

        await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Fail, Part(GameVoiceStage.DisguisePart));
        Assert.Contains("'E2E Disguise r1' with the line resolved None [], expected ContextName yshtola with yshtola",
            Detail(GameVoiceStage.DisguisePart));
    }

    // ── seeds ──

    [Fact]
    public async Task Seeds_ListsTheTokensPerLanguage_AndEveryNamedSpeakerResolvesToThem()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");

        await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Pass, Part(GameVoiceStage.SeedsPart));
        Assert.StartsWith("EN yshtola [yshtola (Y'shtola, 3 clips)]; Y'shtola 1003 -> Name yshtola | ", Detail(GameVoiceStage.SeedsPart));
    }

    [Fact]
    public async Task Seeds_CharacterWithoutTokens_Fails()
    {
        RaiseRankingWhenSpoken("thancred", "urianger");
        _seeds = ["nanamo"];

        await Stage().RunAsync(_rig.Ctx(), GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Fail, Part(GameVoiceStage.SeedsPart));
        Assert.StartsWith("EN nanamo: no token; index tokens with its names: none; EN nanamo: no name has an npc row, its speakers are unchecked | ",
            Detail(GameVoiceStage.SeedsPart));
    }

    [Fact]
    public void JudgeSeed_WithoutTokens_NamesTheIndexTokensCarryingAPartOfItsNames()
    {
        var infos = new Dictionary<string, GameVoiceTokenInfo>
        {
            ["zenos"] = new("zenos", 210, ["I have waited long for this moment, so very long."], null, null, null, false, null),
            ["zenosyaegalvus"] = new("zenosyaegalvus", 12, ["Hm."], null, null, "Zenos yae Galvus", false, GameVoiceCharacterConflictKind.TokenInTwo),
            ["galvusnarration"] = new("galvusnarration", 2, [], "solus", null, null, true, null),
            ["thancred"] = new("thancred", 400, ["Hello."], null, null, "Thancred", false, null),
        };
        GameVoiceStage.SeedSpeaker[] speakers =
            [new("Zenos yae Galvus", 1018053, new GameVoiceSpeakerResolution("zenos", GameVoiceResolutionSource.Name, []))];

        var (_, problems) = GameVoiceStage.JudgeSeed("EN", "zenos", [], infos, speakers, ["Zenos", "Zenos yae Galvus"]);

        Assert.Equal("EN zenos: no token; index tokens with its names: " +
                     "galvusnarration (explicit solus, ignored, 2 clips, ''), " +
                     "zenos (no owner, 210 clips, 'I have waited long for this moment, so very ...'), " +
                     "zenosyaegalvus (auto Zenos yae Galvus, conflict TokenInTwo, 12 clips, 'Hm.')", problems[0]);
    }

    [Fact]
    public void JudgeSeed_SpeakerOfAnotherCharacterOrOtherTokens_IsAProblemPerName()
    {
        var infos = new Dictionary<string, GameVoiceTokenInfo>
        {
            ["yda"] = new("yda", 120, [], null, "lyse", "Yda", false, null),
            ["lysenarration"] = new("lysenarration", 4, [], "lyse", null, null, false, null),
        };
        GameVoiceStage.SeedSpeaker[] speakers =
        [
            new("Yda", 1009, new GameVoiceSpeakerResolution("lyse", GameVoiceResolutionSource.Name, ["yda", "lysenarration"])),
            new("Lyse", 1010, new GameVoiceSpeakerResolution("lyse", GameVoiceResolutionSource.Name, ["yda"])),
            new("Papalymo", 1011, new GameVoiceSpeakerResolution("papalymo", GameVoiceResolutionSource.Name, ["papalymo"])),
            new("Unknown", 0, new GameVoiceSpeakerResolution(null, GameVoiceResolutionSource.None, [])),
        ];

        var (line, problems) = GameVoiceStage.JudgeSeed("DE", "lyse", ["lysenarration", "yda"], infos, speakers, ["Yda", "Lyse"]);

        Assert.Equal("DE lyse [lysenarration (-, 4 clips), yda (Yda, 120 clips)]; Yda 1009 -> Name lyse, Lyse 1010 -> Name lyse, " +
                     "Papalymo 1011 -> Name papalymo, Unknown (no npc row)", line);
        Assert.Equal(["DE lyse: Lyse resolved Name lyse [yda], expected lyse [lysenarration, yda]",
                      "DE lyse: Papalymo resolved Name papalymo [papalymo], expected lyse [lysenarration, yda]"], problems);
    }

    // ── automatic-list (characters window, fake windows) ──

    private readonly FakeWindows _windows = new();
    // What the fake take-over gives the new character as tokens (the real window keeps the speaker's; a broken one would not).
    private Func<string, string[]> _takeOverTokens = _ => [];
    private int _unassignedShown = 0;

    private static GameVoiceAutomaticSpeaker AutoThancred => new("thancred", "Thancred", "Thancred", ["thancred"], 2);

    /// <summary>Every part except automatic-list already reported; the characters windows answer like the real ones.</summary>
    private E2eContext AutomaticOnly(bool speakerAvailable = true)
    {
        foreach (var id in new[] { GameVoiceStage.FirstLinePart, GameVoiceStage.SeedsPart, GameVoiceStage.CharacterPart, GameVoiceStage.TokenPart,
                     GameVoiceStage.DisguisePart, GameVoiceStage.AssignWindowPart, GameVoiceStage.NpcEditPart, GameVoiceStage.AfterReloadPart })
            _rig.State.StageResults.Add(new E2eStageReport(id, SelfTestOutcome.Pass, "", 0));
        _ui = new E2eUiDriver(_windows.Service, a => { a(); return Task.CompletedTask; }, TimeSpan.Zero, TimeSpan.FromMilliseconds(1),
            TimeSpan.FromMilliseconds(200));

        bool TakenOver() => _characters.Current.Characters.Any(c => c.IsActive && c.Names.Any(n => n.Value == "Thancred"));
        _lookup.Setup(l => l.GetAutomaticSpeakersAsync(ClientLanguage.English, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => speakerAvailable && !TakenOver() ? [AutoThancred] : []);

        var list = _windows[OwnedWindowIds.GameVoiceCharacters];
        var detail = _windows[OwnedWindowIds.GameVoiceCharacterDetail];
        list.Steps["type:search=Thancred"] = () => list.Texts = ["Thancred", "2 token(s) · 2 clip(s) · automatic", "Take over"];
        list.Steps["action:gvc-take-over:thancred"] = () =>
        {
            var id = _characters.Apply(GameVoiceCharacterOp.Create("Thancred")).CreatedId!;
            _characters.Apply(GameVoiceCharacterOp.AddName(id, "Thancred"));
            foreach (var token in _takeOverTokens(id)) _characters.Apply(GameVoiceCharacterOp.AddToken(id, token));
            detail.Open = true;
        };
        var pick = detail.List("token-pick", 0, 10);
        var showAll = false;
        var search = "";
        void Count() => pick.Total = search.Length > 0 ? (showAll ? 1 : 0) : showAll ? World.Length : _unassignedShown;
        detail.OnOpen = Count;
        detail.Steps["tab:tokens"] = Count;
        detail.Steps["action:gvc-token-show-all:on"] = () => { showAll = true; Count(); };
        detail.Steps["action:gvc-token-show-all:off"] = () => { showAll = false; Count(); };
        detail.Steps["type:token-search=thancred"] = () => { search = "thancred"; Count(); };
        return _rig.Ctx();
    }

    [Fact]
    public async Task AutomaticList_TakeOverKeepsTheTokens_TokenFilterSplitsUnassignedFromAll_Pass()
    {
        var original = UserEdit();

        var ctx = AutomaticOnly();
        await Stage().RunAsync(ctx, GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Pass, Part(GameVoiceStage.AutomaticListPart));
        Assert.StartsWith("Thancred [thancred] taken over as u-thancred: Name u-thancred [thancred], " +
                          "token pick list 0 unassigned of 3, 'thancred' 1 with all, 0 unassigned only", Detail(GameVoiceStage.AutomaticListPart));
        AssertEditsAre(original);
        Assert.All(new[] { OwnedWindowIds.GameVoiceCharacters, OwnedWindowIds.GameVoiceCharacterDetail }, id => Assert.False(_windows[id].Open));
    }

    [Fact]
    public async Task AutomaticList_TakeOverWithTheSpeakersNpcIds_ResolvesByNpcId_Pass()
    {
        var ctx = AutomaticOnly();
        _windows[OwnedWindowIds.GameVoiceCharacters].Steps["action:gvc-take-over:thancred"] += () =>
            _characters.Apply(GameVoiceCharacterOp.AddNpcId(_characters.Current.Characters.Single(c => c.Origin == GameVoiceCharacterOrigin.Own).Id, 1001));

        await Stage().RunAsync(ctx, GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Pass, Part(GameVoiceStage.AutomaticListPart));
        Assert.StartsWith("Thancred [thancred] taken over as u-thancred: NpcId u-thancred [thancred]", Detail(GameVoiceStage.AutomaticListPart));
    }

    [Fact]
    public async Task AutomaticList_NoAutomaticSpeaker_Skips()
    {
        var ctx = AutomaticOnly(speakerAvailable: false);
        await Stage().RunAsync(ctx, GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Skipped, Part(GameVoiceStage.AutomaticListPart));
        Assert.StartsWith("No speaker of the English text index resolves automatically by its name. | ", Detail(GameVoiceStage.AutomaticListPart));
    }

    [Fact]
    public async Task AutomaticList_TakeOverResolvingOtherTokens_FailsNamingThem()
    {
        _takeOverTokens = _ => ["urianger"];

        var ctx = AutomaticOnly();
        await Stage().RunAsync(ctx, GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Fail, Part(GameVoiceStage.AutomaticListPart));
        Assert.Contains("after the take over Thancred resolved Name u-thancred [urianger, thancred], expected NpcId or Name u-thancred [thancred]",
            Detail(GameVoiceStage.AutomaticListPart));
    }

    [Fact]
    public async Task AutomaticList_FilterShowingAssignedTokens_Fails()
    {
        _unassignedShown = 3;

        var ctx = AutomaticOnly();
        await Stage().RunAsync(ctx, GameVoiceLineRig.Deadline());

        Assert.Equal(SelfTestOutcome.Fail, Part(GameVoiceStage.AutomaticListPart));
        Assert.Contains("token pick list unassigned only: 3 rows, expected 0", Detail(GameVoiceStage.AutomaticListPart));
    }

    [Fact]
    public void EnginePartId_IsNotAnEnginePart() =>
        Assert.Equal("game-voice:engine-qwen-0.6b", GameVoiceStage.EnginePartId(" Qwen-0.6B "));

    // ── disguise plan (pure) ──

    private static GameVoiceCharacterContextName Disguise() =>
        new() { Name = "E2E Disguise r1", Language = "EN", QuestIds = new List<uint> { 70001 } };

    private static string Describe(IEnumerable<GameVoiceCharacterOp> ops) =>
        string.Join("; ", ops.Select(o => $"{o.Kind} {o.CharacterId} {o.NpcId} {o.Text} {o.ContextName?.MatchKey()}".TrimEnd()));

    [Theory]
    [InlineData(StoryContextSource.LineQuest, "T_VER610", 70001u, "quests 70001 from ")]
    [InlineData(StoryContextSource.LineQuestNotAccepted, "T_VER200", 66000u, "quests 66000 from ")]
    [InlineData(StoryContextSource.AcceptedMainScenario, "T_VER610", 70001u, "quests  from 02000")]
    [InlineData(StoryContextSource.Progress, "T_VER610", 0u, "quests  from 02000")]
    public void DisguiseContextName_BindsTheQuestOfALineElseThePatch(StoryContextSource source, string patch, uint quest, string expected)
    {
        var c = GameVoiceStage.DisguiseContextName("E2E Disguise r1", "DE", new StoryContext(patch, source, quest))!;

        Assert.Equal(("E2E Disguise r1", "DE", expected), (c.Name, c.Language, $"quests {string.Join(",", c.QuestIds)} from {c.FromPatch}"));
    }

    [Fact]
    public void DisguiseContextName_WithoutContextOrPatch_IsNull()
    {
        Assert.Null(GameVoiceStage.DisguiseContextName("x", "EN", null));
        Assert.Null(GameVoiceStage.DisguiseContextName("x", "EN", new StoryContext("", StoryContextSource.Progress)));
    }

    [Fact]
    public void PlanDisguise_NameOfABaseCharacter_AddsOnlyTheContextNameToIt()
    {
        var plan = GameVoiceStage.PlanDisguise(_characters.Current, Yshtola, [new GameVoiceNpcInfo(1003, "Y'shtola", "Y'shtola")], Disguise());

        Assert.Equal("yshtola", plan.CharacterId);
        Assert.Equal("AddContextName yshtola 0  " + Disguise().MatchKey(), Describe(plan.OpsFor("yshtola")));
    }

    [Fact]
    public void PlanDisguise_IdOfAnOwnCharacter_AddsTheContextNameToThatOne()
    {
        var id = _characters.Apply(GameVoiceCharacterOp.Create("Mystery")).CreatedId!;
        _characters.Apply(GameVoiceCharacterOp.AddNpcId(id, 1001));

        var plan = GameVoiceStage.PlanDisguise(_characters.Current, Thancred, [new GameVoiceNpcInfo(1001, "Thancred", "Thancred")], Disguise());

        Assert.Equal(id, plan.CharacterId);
    }

    [Fact]
    public void PlanDisguise_NewCharacter_GetsTheRowsWithTheNpcsOneEnglishName_PlusTheContextName()
    {
        GameVoiceNpcInfo[] rows =
        [
            new(1001, "Thancred", "Thancred"),
            new(1005, "Thancred", "Thancred"),
            new(1009, "Thancred", "Thancred Waters"),
            new(1010, "Thancred's Shadow", "Thancred's Shadow"),
        ];

        var plan = GameVoiceStage.PlanDisguise(_characters.Current, Thancred, rows, Disguise());

        Assert.Equal((null, "Thancred"), (plan.CharacterId, plan.DisplayName));
        Assert.Equal("AddNpcId u-thancred 1001; AddNpcId u-thancred 1005; AddContextName u-thancred 0  " + Disguise().MatchKey(),
            Describe(plan.OpsFor("u-thancred")));
    }

    [Fact]
    public void PlanDisguise_NewCharacterWithoutRows_TakesTheTokenExplicitly()
    {
        var plan = GameVoiceStage.PlanDisguise(_characters.Current, Urianger, [], Disguise());

        Assert.Equal("AddToken u-urianger 0 urianger; AddContextName u-urianger 0  " + Disguise().MatchKey(),
            Describe(plan.OpsFor("u-urianger")));
    }
}
