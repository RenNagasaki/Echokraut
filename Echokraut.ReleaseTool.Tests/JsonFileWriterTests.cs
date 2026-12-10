using System.Text;
using System.Text.Json.Nodes;
using Echokraut.ReleaseTool.Json;
using Echokraut.ReleaseTool.Tests.TestSupport;

namespace Echokraut.ReleaseTool.Tests;

public sealed class JsonFileWriterTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void RoundTripOfTheFixture_IsByteIdentical()
    {
        var original = Fixtures.Bytes("pluginmaster.json");
        var path = _dir.File("out.json");

        JsonFileWriter.WriteFile(path, JsonNode.Parse(original)!);

        var written = File.ReadAllBytes(path);
        Assert.Equal(original, written);
        var text = Encoding.UTF8.GetString(written);
        Assert.Contains("A TTS Plugin that breaks the silence! For self hosted AllTalk instance.", text);
        Assert.Contains("you just used.\\n\\nMay be used as a supplement/replacement to the actions' VFXs", text);
        Assert.StartsWith("[\n  {\n    \"Author\": \"RenNagasaki\",\n", text);
        Assert.EndsWith("  }\n]\n", text);
    }

    [Fact]
    public void CrlfInput_IsWrittenWithLfOnly()
    {
        var lf = Fixtures.Text("pluginmaster.json");
        var crlf = lf.Replace("\n", "\r\n");

        var written = JsonFileWriter.Serialize(JsonNode.Parse(crlf)!);

        Assert.Equal(lf, written);
        Assert.DoesNotContain('\r', written);
    }

    [Fact]
    public void Serialize_KeepsNonAsciiAndHtmlCharactersUnescaped()
    {
        var node = new JsonObject { ["text"] = "Gr\u00fc\u00dfe & <tags> 'quoted' \"q\"\ttab", ["n"] = 1 };

        Assert.Equal("{\n  \"text\": \"Gr\u00fc\u00dfe & <tags> 'quoted' \\\"q\\\"\\ttab\",\n  \"n\": 1\n}\n",
            JsonFileWriter.Serialize(node));
    }

    [Fact]
    public void WriteFile_HasNoByteOrderMark()
    {
        var path = _dir.File("out.json");

        JsonFileWriter.WriteFile(path, new JsonArray());

        Assert.Equal("[]\n"u8.ToArray(), File.ReadAllBytes(path));
    }
}
