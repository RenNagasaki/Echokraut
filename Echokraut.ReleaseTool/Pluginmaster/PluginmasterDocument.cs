using System.Text.Json.Nodes;
using Echokraut.ReleaseTool.Json;
using Echokraut.ReleaseTool.Versioning;

namespace Echokraut.ReleaseTool.Pluginmaster;

internal sealed class PluginmasterDocument
{
    private readonly JsonArray _plugins;

    private PluginmasterDocument(JsonArray plugins) => _plugins = plugins;

    public static PluginmasterDocument Load(string path) =>
        JsonRead.ParseFile(path, "pluginmaster") is JsonArray plugins
            ? new PluginmasterDocument(plugins)
            : throw new ReleaseToolException($"pluginmaster {path} is not a JSON array");

    public PluginEntry? Find(string internalName)
    {
        var entry = _plugins.OfType<JsonObject>()
            .FirstOrDefault(p => JsonRead.String(p, "InternalName") == internalName);
        return entry == null ? null : new PluginEntry(internalName, entry);
    }

    public void Save(string path) => JsonFileWriter.WriteFile(path, _plugins);
}

internal sealed class PluginEntry(string internalName, JsonObject entry)
{
    public string InternalName { get; } = internalName;

    public Version StableVersion =>
        PluginTag.ParseVersion(JsonRead.String(entry, "AssemblyVersion"), $"{InternalName} AssemblyVersion");

    public Version? TestingVersion =>
        JsonRead.String(entry, "TestingAssemblyVersion") is { } testing
            ? PluginTag.ParseVersion(testing, $"{InternalName} TestingAssemblyVersion")
            : null;

    public void SetTesting(string version, int apiLevel, string downloadUrl)
    {
        entry["TestingAssemblyVersion"] = version;
        entry["TestingDalamudApiLevel"] = apiLevel;
        entry["DownloadLinkTesting"] = downloadUrl;
    }

    public void SetStable(string version, int apiLevel, string downloadUrl)
    {
        entry["AssemblyVersion"] = version;
        entry["DalamudApiLevel"] = apiLevel;
        entry["DownloadLinkInstall"] = downloadUrl;
        entry["DownloadLinkUpdate"] = downloadUrl;
    }
}
