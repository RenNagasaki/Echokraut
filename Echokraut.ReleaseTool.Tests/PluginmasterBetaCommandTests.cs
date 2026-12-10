using Echokraut.ReleaseTool.Commands;
using Echokraut.ReleaseTool.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace Echokraut.ReleaseTool.Tests;

public sealed class PluginmasterBetaCommandTests : IDisposable
{
    private const string Url = "https://github.com/RenNagasaki/Echokraut/releases/download/0.20.1.0/latest.zip";
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 10, 6, 0, 0, TimeSpan.Zero));
    private readonly string _pluginmaster;
    private readonly string _rolloutDir;
    private readonly string _rolloutFile;
    private ToolHarness _tool = new();

    public PluginmasterBetaCommandTests()
    {
        _pluginmaster = _dir.File("pluginmaster.json");
        File.Copy(Fixtures.PluginmasterPath, _pluginmaster);
        _rolloutDir = Path.Combine(_dir.Path, "rollout");
        _rolloutFile = Path.Combine(_rolloutDir, "Echokraut.json");
    }

    public void Dispose() => _dir.Dispose();

    private Task<int> RunAsync(string tag = "0.20.1.0", string apiLevel = "16", string plugin = "Echokraut", string url = Url,
        bool dryRun = false)
    {
        _tool = new ToolHarness();
        string[] args =
        [
            "pluginmaster-beta", "--pluginmaster", _pluginmaster, "--rollout-dir", _rolloutDir, "--plugin", plugin,
            "--tag", tag, "--api-level", apiLevel, "--download-url", url, .. dryRun ? new[] { "--dry-run" } : [],
        ];
        return _tool.RunAsync(new PluginmasterBetaCommand(_time, _tool.Output), args);
    }

    private static string Rollout(string version, string betaSince, bool hold, int apiLevel = 16, string url = Url) =>
        "{\n" +
        "  \"plugin\": \"Echokraut\",\n" +
        $"  \"version\": \"{version}\",\n" +
        $"  \"apiLevel\": {apiLevel},\n" +
        $"  \"downloadUrl\": \"{url}\",\n" +
        $"  \"betaSince\": \"{betaSince}\",\n" +
        $"  \"hold\": {(hold ? "true" : "false")}\n" +
        "}\n";

    private static string[] Lines(string path) => File.ReadAllText(path).Split('\n');

    private string WithTesting(string version, int apiLevel, string url)
    {
        var text = File.ReadAllText(Fixtures.PluginmasterPath)
            .Replace("\"TestingAssemblyVersion\": \"0.19.3.2\"", $"\"TestingAssemblyVersion\": \"{version}\"")
            .Replace("\"TestingDalamudApiLevel\": 15,", $"\"TestingDalamudApiLevel\": {apiLevel},")
            .Replace("\"DownloadLinkTesting\": \"https://github.com/RenNagasaki/Echokraut/releases/download/0.19.3.2/latest.zip\"",
                $"\"DownloadLinkTesting\": \"{url}\"");
        File.WriteAllText(_pluginmaster, text);
        return text;
    }

    [Fact]
    public async Task RealFixture_ChangesExactlyTheThreeTestingLinesOfEchokraut()
    {
        var exit = await RunAsync();

        Assert.Equal(0, exit);
        var before = Lines(Fixtures.PluginmasterPath);
        var after = Lines(_pluginmaster);
        Assert.Equal(before.Length, after.Length);
        var changed = Enumerable.Range(0, before.Length).Where(i => before[i] != after[i]).ToArray();
        Assert.Equal(new[] {8, 12, 14}, changed);
        Assert.Equal("    \"TestingAssemblyVersion\": \"0.20.1.0\",", after[8]);
        Assert.Equal("    \"TestingDalamudApiLevel\": 16,", after[12]);
        Assert.Equal($"    \"DownloadLinkTesting\": \"{Url}\",", after[14]);
        Assert.EndsWith("]\n", File.ReadAllText(_pluginmaster));
    }

    [Fact]
    public async Task Bump_WritesTheRolloutFileWithBetaSinceFromTheClock()
    {
        await RunAsync();

        Assert.Equal(Rollout("0.20.1.0", "2026-12-10T06:00:00Z", hold: false), File.ReadAllText(_rolloutFile));
        Assert.Equal(
            "testing channel of Echokraut set to 0.20.1.0 (Dalamud API level 16)\n" +
            $"rollout file {_rolloutFile}: betaSince 2026-12-10T06:00:00Z\n",
            _tool.Stdout);
    }

    [Fact]
    public async Task RerunWithTheSameTag_WritesNothingAndKeepsBetaSince()
    {
        await RunAsync();
        var pluginmasterAfterFirst = File.ReadAllBytes(_pluginmaster);
        _time.Advance(TimeSpan.FromDays(1));

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal("testing channel already at 0.20.1.0\n", _tool.Stdout);
        Assert.Equal(Rollout("0.20.1.0", "2026-12-10T06:00:00Z", hold: false), File.ReadAllText(_rolloutFile));
        Assert.Equal(pluginmasterAfterFirst, File.ReadAllBytes(_pluginmaster));
    }

    [Fact]
    public async Task NewerTag_RestartsBetaSinceAndKeepsHold()
    {
        WithTesting("0.20.1.0", 16, Url);
        Directory.CreateDirectory(_rolloutDir);
        File.WriteAllText(_rolloutFile, Rollout("0.20.1.0", "2026-12-01T06:00:00Z", hold: true));
        var newUrl = Url.Replace("0.20.1.0", "0.20.1.1");

        var exit = await RunAsync(tag: "0.20.1.1", url: newUrl);

        Assert.Equal(0, exit);
        Assert.Equal(Rollout("0.20.1.1", "2026-12-10T06:00:00Z", hold: true, url: newUrl), File.ReadAllText(_rolloutFile));
        Assert.EndsWith("hold kept\n", _tool.Stdout);
        Assert.Contains("\"TestingAssemblyVersion\": \"0.20.1.1\",", File.ReadAllText(_pluginmaster));
    }

    [Fact]
    public async Task TagEqualToStable_IsAlreadyPromotedAndWritesNothing()
    {
        var exit = await RunAsync(tag: "0.19.3.2");

        Assert.Equal(0, exit);
        Assert.Equal("already promoted\n", _tool.Stdout);
        Assert.Equal(Fixtures.Bytes("pluginmaster.json"), File.ReadAllBytes(_pluginmaster));
        Assert.False(Directory.Exists(_rolloutDir));
    }

    [Fact]
    public async Task TagOlderThanStable_IsRefused()
    {
        var exit = await RunAsync(tag: "0.19.3.1");

        Assert.Equal(1, exit);
        Assert.Equal("error: 0.19.3.1 is older than the stable version 0.19.3.2 of Echokraut\n", _tool.Stderr);
        Assert.Equal(Fixtures.Bytes("pluginmaster.json"), File.ReadAllBytes(_pluginmaster));
    }

    [Fact]
    public async Task TagOlderThanTesting_IsRefused()
    {
        var text = WithTesting("0.20.2.0", 16, Url);

        var exit = await RunAsync(tag: "0.20.1.0");

        Assert.Equal(1, exit);
        Assert.Equal("error: 0.20.1.0 is older than the testing version 0.20.2.0 of Echokraut\n", _tool.Stderr);
        Assert.Equal(text, File.ReadAllText(_pluginmaster));
        Assert.False(Directory.Exists(_rolloutDir));
    }

    [Fact]
    public async Task UnknownPlugin_IsRefused()
    {
        var exit = await RunAsync(plugin: "Nope");

        Assert.Equal(1, exit);
        Assert.Equal($"error: plugin Nope is not in {_pluginmaster}\n", _tool.Stderr);
        Assert.Equal(Fixtures.Bytes("pluginmaster.json"), File.ReadAllBytes(_pluginmaster));
    }

    [Fact]
    public async Task InvalidRolloutFile_IsRefusedAndNothingIsWritten()
    {
        Directory.CreateDirectory(_rolloutDir);
        File.WriteAllText(_rolloutFile, "{ not json");

        var exit = await RunAsync();

        Assert.Equal(1, exit);
        Assert.StartsWith($"error: rollout file {_rolloutFile} is not valid JSON: ", _tool.Stderr);
        Assert.Equal(Fixtures.Bytes("pluginmaster.json"), File.ReadAllBytes(_pluginmaster));
        Assert.Equal("{ not json", File.ReadAllText(_rolloutFile));
    }

    [Fact]
    public async Task TestingAtTagWithoutRolloutFile_WritesTheRolloutFile()
    {
        var text = WithTesting("0.20.1.0", 16, Url);

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal(Rollout("0.20.1.0", "2026-12-10T06:00:00Z", hold: false), File.ReadAllText(_rolloutFile));
        Assert.Equal(text, File.ReadAllText(_pluginmaster));
    }

    [Fact]
    public async Task EntryWithoutTestingApiLevel_GetsThePropertyAppended()
    {
        var exit = await RunAsync(plugin: "Echosync", tag: "0.10.1.0", apiLevel: "15",
            url: "https://github.com/RenNagasaki/Echosync/releases/download/0.10.1.0/Echosync.zip");

        Assert.Equal(0, exit);
        var after = Lines(_pluginmaster);
        Assert.Equal("    \"IconUrl\": \"https://raw.githubusercontent.com/RenNagasaki/Echosync/master/Echosync.png\",", after[32]);
        Assert.Equal("    \"TestingDalamudApiLevel\": 15", after[33]);
        Assert.Equal("  },", after[34]);
        Assert.Equal("    \"TestingAssemblyVersion\": \"0.10.1.0\",", after[25]);
        Assert.Equal(Lines(Fixtures.PluginmasterPath).Length + 1, after.Length);
    }

    [Fact]
    public async Task DryRun_PrintsTheSameOutputAndWritesNothing()
    {
        await RunAsync(dryRun: true);
        var dryOutput = _tool.Stdout;

        Assert.Equal(Fixtures.Bytes("pluginmaster.json"), File.ReadAllBytes(_pluginmaster));
        Assert.False(Directory.Exists(_rolloutDir));

        await RunAsync();
        Assert.Equal(_tool.Stdout, dryOutput);
    }
}
