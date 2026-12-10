using System.Text.Json;
using System.Text.Json.Nodes;

namespace Echokraut.ReleaseTool.Json;

internal static class JsonRead
{
    public static JsonNode ParseFile(string path, string what)
    {
        if (!File.Exists(path))
            throw new ReleaseToolException($"{what} {path} does not exist");
        try
        {
            return JsonNode.Parse(File.ReadAllText(path))
                   ?? throw new ReleaseToolException($"{what} {path} is not valid JSON: null document");
        }
        catch (JsonException e)
        {
            throw new ReleaseToolException($"{what} {path} is not valid JSON: {e.Message}");
        }
    }

    public static JsonNode ParseText(string text, string what)
    {
        try
        {
            return JsonNode.Parse(text) ?? throw new ReleaseToolException($"{what} is not valid JSON: null document");
        }
        catch (JsonException e)
        {
            throw new ReleaseToolException($"{what} is not valid JSON: {e.Message}");
        }
    }

    public static string? String(JsonObject obj, string name) =>
        obj[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static long? Long(JsonObject obj, string name) =>
        obj[name] is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;

    public static int? Int(JsonObject obj, string name) =>
        obj[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    public static bool? Bool(JsonObject obj, string name) =>
        obj[name] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;
}
