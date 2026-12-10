using System.Text;

namespace Echokraut.ReleaseTool.Output;

internal static class EnvFile
{
    public static void Write(string path, IEnumerable<KeyValuePair<string, string>> values)
    {
        var text = new StringBuilder();
        foreach (var (key, value) in values)
            text.Append(key).Append('=').Append(value).Append('\n');
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
    }
}
