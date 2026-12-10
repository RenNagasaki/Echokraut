using System.Text.Json.Nodes;
using Echokraut.ReleaseTool.Commands;
using Echokraut.ReleaseTool.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace Echokraut.ReleaseTool.Tests;

public sealed class PluginmasterPromoteCommandTests : IDisposable
{
    private const string Url = "https://github.com/RenNagasaki/Echokraut/releases/download/0.20.1.0/latest.zip";
    private static readonly DateTimeOffset BetaSince = new(2026, 12, 10, 6, 0, 0, TimeSpan.Zero);
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(BetaSince);
    private readonly ToolHarness _tool = new();
    private readonly string _pluginmaster;
    private readonly string _rolloutDir;

    public PluginmasterPromoteCommandTests()
    {
        _pluginmaster = _dir.File("pluginmaster.json");
        _rolloutDir = Path.Combine(_dir.Path, "rollout");
        Directory.CreateDirectory(_rolloutDir);
        WritePluginmaster(testing: "0.20.1.0");
    }

    public void Dispose() => _dir.Dispose();

    private void WritePluginmaster(string testing) =>
        File.WriteAllText(_pluginmaster, File.ReadAllText(Fixtures.PluginmasterPath)
            .Replace("\"TestingAssemblyVersion\": \"0.19.3.2\"", $"\"TestingAssemblyVersion\": \"{testing}\""));

    private void WriteRollout(string plugin = "Echokraut", string version = "0.20.1.0", bool hold = false, int apiLevel = 16,
        string url = Url) =>
        File.WriteAllText(Path.Combine(_rolloutDir, plugin + ".json"),
            $"{{\n  \"plugin\": \"{plugin}\",\n  \"version\": \"{version}\",\n  \"apiLevel\": {apiLevel},\n" +
            $"  \"downloadUrl\": \"{url}\",\n  \"betaSince\": \"2026-12-10T06:00:00Z\",\n  \"hold\": {(hold ? "true" : "false")}\n}}\n");

    private Task<int> RunAsync(string rolloutDir) =>
        _tool.RunAsync(new PluginmasterPromoteCommand(_time, _tool.Output),
            "pluginmaster-promote", "--pluginmaster", _pluginmaster, "--rollout-dir", rolloutDir, "--min-age-days", "3");

    private Task<int> RunAsync() => RunAsync(_rolloutDir);

    private JsonObject Entry(string name) =>
        JsonNode.Parse(File.ReadAllText(_pluginmaster))!.AsArray().OfType<JsonObject>()
            .Single(p => (string)p["InternalName"]! == name);

    [Fact]
    public async Task TwoDaysTwentyThreeHours_IsSkipped()
    {
        WriteRollout();
        var before = File.ReadAllText(_pluginmaster);
        _time.Advance(TimeSpan.FromDays(2) + TimeSpan.FromHours(23));

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal(
            "skip Echokraut: 0.20.1.0 in testing since 2026-12-10T06:00:00Z, due 2026-12-13T06:00:00Z\nnothing to promote\n",
            _tool.Stdout);
        Assert.Equal(before, File.ReadAllText(_pluginmaster));
    }

    [Fact]
    public async Task ExactlyThreeDays_PromotesTheFourStableFields()
    {
        WriteRollout();
        _time.Advance(TimeSpan.FromDays(3));

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal("promoted Echokraut 0.20.1.0\n", _tool.Stdout);
        var entry = Entry("Echokraut");
        Assert.Equal("0.20.1.0", (string)entry["AssemblyVersion"]!);
        Assert.Equal(16, (int)entry["DalamudApiLevel"]!);
        Assert.Equal(Url, (string)entry["DownloadLinkInstall"]!);
        Assert.Equal(Url, (string)entry["DownloadLinkUpdate"]!);
        Assert.True(File.Exists(Path.Combine(_rolloutDir, "Echokraut.json")));

        var before = File.ReadAllText(Fixtures.PluginmasterPath).Split('\n');
        var after = File.ReadAllText(_pluginmaster).Split('\n');
        Assert.Equal(new[] {7, 8, 11, 13, 15}, Enumerable.Range(0, before.Length).Where(i => before[i] != after[i]).ToArray());
    }

    [Fact]
    public async Task Hold_IsSkipped()
    {
        WriteRollout(hold: true);
        _time.Advance(TimeSpan.FromDays(10));

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal("skip Echokraut: hold\nnothing to promote\n", _tool.Stdout);
        Assert.Equal("0.19.3.2", (string)Entry("Echokraut")["AssemblyVersion"]!);
    }

    [Fact]
    public async Task AlreadyPromoted_IsSkipped()
    {
        WriteRollout(version: "0.19.3.2");
        WritePluginmaster(testing: "0.19.3.2");
        _time.Advance(TimeSpan.FromDays(10));

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal("skip Echokraut: 0.19.3.2 already promoted\nnothing to promote\n", _tool.Stdout);
        Assert.Equal(File.ReadAllText(Fixtures.PluginmasterPath), File.ReadAllText(_pluginmaster));
    }

    [Fact]
    public async Task TestingEditedByHand_IsSkippedWithAWarning()
    {
        WriteRollout();
        WritePluginmaster(testing: "0.20.1.5");
        _time.Advance(TimeSpan.FromDays(10));

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal("warning: skip Echokraut: testing channel is 0.20.1.5, rollout file says 0.20.1.0 (edited by hand?)\n",
            _tool.Stderr);
        Assert.Equal("nothing to promote\n", _tool.Stdout);
        Assert.Equal("0.19.3.2", (string)Entry("Echokraut")["AssemblyVersion"]!);
    }

    [Fact]
    public async Task InvalidRolloutNextToADueOne_PromotesTheValidOneAndExitsOne()
    {
        File.WriteAllText(Path.Combine(_rolloutDir, "Broken.json"), "{ \"plugin\": ");
        WriteRollout();
        _time.Advance(TimeSpan.FromDays(3));

        var exit = await RunAsync();

        Assert.Equal(1, exit);
        Assert.StartsWith($"error: rollout file {Path.Combine(_rolloutDir, "Broken.json")} is not valid JSON: ", _tool.Stderr);
        Assert.Equal("promoted Echokraut 0.20.1.0\n", _tool.Stdout);
        Assert.Equal("0.20.1.0", (string)Entry("Echokraut")["AssemblyVersion"]!);
    }

    [Fact]
    public async Task RolloutForAPluginMissingInPluginmaster_IsAnError()
    {
        WriteRollout(plugin: "Ghost");
        _time.Advance(TimeSpan.FromDays(3));

        var exit = await RunAsync();

        Assert.Equal(1, exit);
        Assert.Equal(
            $"error: rollout file {Path.Combine(_rolloutDir, "Ghost.json")}: plugin Ghost is not in the pluginmaster\n",
            _tool.Stderr);
    }

    [Fact]
    public async Task EmptyDirectory_PrintsNothingToPromote()
    {
        var before = File.ReadAllBytes(_pluginmaster);

        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal("nothing to promote\n", _tool.Stdout);
        Assert.Equal(before, File.ReadAllBytes(_pluginmaster));
    }

    [Fact]
    public async Task MissingDirectory_PrintsNothingToPromote()
    {
        var exit = await RunAsync(Path.Combine(_dir.Path, "no-rollout"));

        Assert.Equal(0, exit);
        Assert.Equal("nothing to promote\n", _tool.Stdout);
    }
}
