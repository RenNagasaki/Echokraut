namespace Echokraut.ReleaseTool.Tests.TestSupport;

internal static class Fixtures
{
    public static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    public static byte[] Bytes(string name) => File.ReadAllBytes(PathOf(name));

    public static string Text(string name) => File.ReadAllText(PathOf(name));

    public static string PluginmasterPath => PathOf("pluginmaster.json");

    public static string ChangelogEnPath => PathOf("v0.20.0.0_EN.txt");

    public static string ChangelogDePath => PathOf("v0.20.0.0_DE.txt");
}
