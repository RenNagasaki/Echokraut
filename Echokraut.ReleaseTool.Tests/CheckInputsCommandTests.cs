using System.IO.Compression;
using Echokraut.ReleaseTool.Commands;
using Echokraut.ReleaseTool.Tests.TestSupport;

namespace Echokraut.ReleaseTool.Tests;

public sealed class CheckInputsCommandTests : IDisposable
{
    private const string Tag = "0.20.1.0";
    private readonly TempDir _dir = new();
    private readonly ToolHarness _tool = new();
    private readonly string _changelogs;
    private readonly string _envOut;

    public CheckInputsCommandTests()
    {
        _changelogs = Path.Combine(_dir.Path, "Changelogs");
        Directory.CreateDirectory(_changelogs);
        File.Copy(Fixtures.ChangelogEnPath, Path.Combine(_changelogs, $"v{Tag}_EN.txt"));
        File.Copy(Fixtures.ChangelogDePath, Path.Combine(_changelogs, $"v{Tag}_DE.txt"));
        WriteCsproj(Tag, includeDe: true);
        _dir.Write("checklist.json", $"{{\n  \"plugin\": \"Echokraut\",\n  \"version\": \"{Tag}\",\n  \"components\": []\n}}\n");
        WriteManifest(Tag);
        WriteZip("Echokraut.dll", "Echokraut.json");
        _envOut = _dir.File("release.env");
    }

    public void Dispose() => _dir.Dispose();

    private void WriteCsproj(string version, bool includeDe)
    {
        var de = includeDe ? $"    <EmbeddedResource Include=\"Resources\\Changelogs\\v{Tag}_DE.txt\" />\n" : "";
        _dir.Write("Echokraut.csproj",
            "<Project Sdk=\"Dalamud.NET.Sdk/15.0.0\">\n" +
            "  <PropertyGroup>\n" +
            $"    <Version>{version}</Version>\n" +
            "    <AssemblyVersion></AssemblyVersion>\n" +
            "  </PropertyGroup>\n" +
            "  <ItemGroup>\n" +
            "    <EmbeddedResource Include=\"Resources\\Changelogs\\v0.20.0.0_EN.txt\" />\n" +
            $"    <EmbeddedResource Include=\"Resources\\Changelogs\\v{Tag}_EN.txt\" />\n" +
            de +
            "    <PackageReference Include=\"Something\" Version=\"9.9.9\" />\n" +
            "  </ItemGroup>\n" +
            "</Project>\n");
    }

    private void WriteManifest(string version) =>
        _dir.Write("Echokraut.json",
            $"{{\n  \"Author\": \"x\",\n  \"InternalName\": \"Echokraut\",\n  \"AssemblyVersion\": \"{version}\",\n  \"DalamudApiLevel\": 15\n}}\n");

    private void WriteZip(params string[] entries)
    {
        var path = _dir.File("latest.zip");
        File.Delete(path);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var entry in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open());
            writer.Write("content of " + entry);
        }
    }

    private Task<int> RunAsync(string tag = Tag) =>
        _tool.RunAsync(new CheckInputsCommand(_tool.Output),
            "check-inputs", "--tag", tag, "--csproj", _dir.File("Echokraut.csproj"), "--changelogs", _changelogs,
            "--checklist", _dir.File("checklist.json"), "--manifest", _dir.File("Echokraut.json"),
            "--zip", _dir.File("latest.zip"), "--env-out", _envOut);

    private async Task AssertRefused(string expectedError, string tag = Tag)
    {
        var exit = await RunAsync(tag);

        Assert.Equal(1, exit);
        Assert.Equal($"error: {expectedError}\n", _tool.Stderr);
        Assert.False(File.Exists(_envOut));
    }

    [Fact]
    public async Task ConsistentInputs_WriteTheApiLevel()
    {
        var exit = await RunAsync();

        Assert.Equal(0, exit);
        Assert.Equal("RELEASE_API_LEVEL=15\n", File.ReadAllText(_envOut));
        Assert.Equal("", _tool.Stderr);
    }

    [Theory]
    [InlineData("ELI-1.3.5.0", "'ELI-1.3.5.0' is not a plugin tag (expected four numbers like 0.20.1.0)")]
    [InlineData("0.20.0", "'0.20.0' is not a plugin tag (expected four numbers like 0.20.1.0)")]
    [InlineData("0.20.1.0\n", "'0.20.1.0\\n' is not a plugin tag (expected four numbers like 0.20.1.0)")]
    [InlineData("0.20.1.\u0661", "'0.20.1.\u0661' is not a plugin tag (expected four numbers like 0.20.1.0)")]
    [InlineData("0.20.1.99999999999", "'0.20.1.99999999999' is not a plugin tag (expected four numbers like 0.20.1.0)")]
    public async Task NonPluginTags_AreRefused(string tag, string error)
    {
        await AssertRefused(error, tag);
    }

    [Fact]
    public async Task TagDifferentFromCsprojVersion_IsRefused()
    {
        WriteCsproj("0.20.0.1", includeDe: true);

        await AssertRefused("tag 0.20.1.0 does not match the csproj <Version> '0.20.0.1'");
    }

    [Fact]
    public async Task MissingEmbeddedResourceLine_IsRefused()
    {
        WriteCsproj(Tag, includeDe: false);

        await AssertRefused("csproj has no <EmbeddedResource Include=\"Resources\\Changelogs\\v0.20.1.0_DE.txt\" />");
    }

    [Fact]
    public async Task MissingGermanChangelog_IsRefused()
    {
        var path = Path.Combine(_changelogs, $"v{Tag}_DE.txt");
        File.Delete(path);

        await AssertRefused($"changelog {path} does not exist");
    }

    [Fact]
    public async Task BlankEnglishChangelog_IsRefused()
    {
        var path = Path.Combine(_changelogs, $"v{Tag}_EN.txt");
        File.WriteAllText(path, "  \n\n");

        await AssertRefused($"changelog {path} is blank");
    }

    [Fact]
    public async Task ChecklistVersionDifferentFromTag_IsRefused()
    {
        _dir.Write("checklist.json", "{\n  \"version\": \"0.20.0.0\"\n}\n");

        await AssertRefused("checklist \"version\" '0.20.0.0' does not match tag 0.20.1.0");
    }

    [Fact]
    public async Task ManifestAssemblyVersionDifferentFromTag_IsRefused()
    {
        WriteManifest("0.20.0.0");

        await AssertRefused("manifest AssemblyVersion '0.20.0.0' does not match tag 0.20.1.0");
    }

    [Fact]
    public async Task ZipWithoutManifest_IsRefused()
    {
        WriteZip("Echokraut.dll", "sub/Echokraut.json");

        await AssertRefused($"zip {_dir.File("latest.zip")} has no Echokraut.json at its root");
    }
}
