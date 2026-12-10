using System.IO;
using System.Linq;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Echokraut.Tests;

/// <summary>
/// OmniVoice on the plugin side: the steps config and its start argument, the embedded engine catalog
/// (the wrapper's engines.json at echokrautts 258592e plus the plugin-only Pocket languages) and the
/// translations of every new text.
/// </summary>
public class OmniVoiceEngineTests
{
    private const string OmniVoiceDescription =
        "Needs an NVIDIA graphics card and about 4 GB of free VRAM next to the game. No streaming: speech starts once the whole line is done; the steps option trades speed for quality (8 fast, 16 recommended, 32 slowest), measured first audio about 1 / 2 / 4 s on a high-end card while the game keeps the GPU busy.";

    private const string Qwen06Description =
        "Close match to the reference voice at a smaller size than Qwen 1.7B. Needs an NVIDIA graphics card (AMD with ROCm is experimental) and about 4 GB of free VRAM next to the game; keeps the GPU busy while it speaks.";

    private const string Qwen17Description =
        "Like Qwen 0.6B but sounds better. For strong NVIDIA graphics cards with about 5 GB of free VRAM next to the game.";

    private const string PocketDescription =
        "Runs on the processor, so your graphics card stays with the game, and sounds clearly better than MOSS. One model per language (no Japanese); needs a reasonably fast CPU.";

    [Fact]
    public void Steps_DefaultIsSixteen()
    {
        var ek = new EchokrauTtsData();

        Assert.Equal(16, ek.OmniVoiceSteps);
        Assert.Equal("16", ek.OmniVoiceStepsArg);
    }

    [Theory]
    [InlineData(8, "8")]
    [InlineData(16, "16")]
    [InlineData(32, "32")]
    [InlineData(7, "16")]
    [InlineData(0, "16")]
    [InlineData(64, "16")]
    [InlineData(-8, "16")]
    public void StepsArg_OfferedValuesPass_AnythingElseFallsBackToSixteen(int stored, string expected)
        => Assert.Equal(expected, new EchokrauTtsData { OmniVoiceSteps = stored }.OmniVoiceStepsArg);

    [Fact]
    public void StepsArg_IgnoresAGermanCulture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            Assert.Equal("32", new EchokrauTtsData { OmniVoiceSteps = 32 }.OmniVoiceStepsArg);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    private static readonly string[] FixedKeys =
    [
        "OmniVoice: diffusion steps",
        "8 - fastest, may drop words on short lines",
        "16 - recommended",
        "32 - slowest, marginally better",
        "Running with {0} diffusion steps",
        "Running with {0} diffusion steps - {1} takes effect after the next installer update (comes with a plugin update)",
    ];

    [Fact]
    public void OmniVoiceTexts_AreTranslated()
    {
        var engines = TtsEngineCatalogService.Parse(File.ReadAllText(TestPaths.EnginesJsonPath))!;
        var omnivoice = Assert.Single(engines, e => e.Id == "omnivoice").Description;
        var qwen06 = Assert.Single(engines, e => e.Id == "qwen-0.6b").Description;

        LocAssert.Translated(
        [
            .. FixedKeys,
            omnivoice,
            qwen06,
            // The 0.0.2.0 wrapper tag still serves the old Qwen 0.6B text.
            "Closest match to the reference voice. Needs an NVIDIA graphics card (AMD with ROCm is experimental) and about 4 GB of free VRAM next to the game; keeps the GPU busy while it speaks.",
        ]);
    }

    [Fact]
    public void StepsText_UsesExactlyTheFixedKeys()
        => Assert.Equal(FixedKeys, OmniVoiceStepsText.Keys);

    [Fact]
    public void EmbeddedCatalog_IsTheWrapperFileAt258592e_FieldByField()
    {
        var engines = TtsEngineCatalogService.Parse(File.ReadAllText(TestPaths.EnginesJsonPath))!;

        Assert.Equal(1, (int)JObject.Parse(File.ReadAllText(TestPaths.EnginesJsonPath))["version"]!);
        var expected = new (string Id, string Name, string Description, int Quality, string Hardware, double VramGb, int Cores, string Load, string MinVersion)[]
        {
            ("omnivoice", "OmniVoice", OmniVoiceDescription, 5, "gpu", 4, 0, "high", "0.0.3.0"),
            ("qwen-1.7b", "Qwen 1.7B", Qwen17Description, 5, "gpu", 5, 0, "high", "0.0.2.0"),
            ("qwen-0.6b", "Qwen 0.6B", Qwen06Description, 4, "gpu", 4, 0, "high", "0.0.2.0"),
            ("xtts", "XTTS", "", 4, "gpu", 3, 0, "medium", "0.0.0.1"),
            ("f5", "F5", "", 3, "gpu", 2, 0, "medium", "0.0.0.1"),
            ("pocket", "Pocket TTS", PocketDescription, 3, "cpu", 0, 4, "medium", "0.0.2.0"),
            ("moss", "MOSS", "", 1, "cpu", 0, 0, "low", "0.0.1.0"),
        };
        Assert.Equal(expected,
            engines.Select(e => (e.Id, e.Name, e.Description, e.Quality, e.Hardware, e.VramGb, e.Cores, e.Load, e.MinVersion)).ToArray());
    }

    [Fact]
    public void EmbeddedCatalog_KeepsThePluginOnlyPocketLanguages_WithoutJapanese()
    {
        var engines = TtsEngineCatalogService.Parse(File.ReadAllText(TestPaths.EnginesJsonPath))!;

        Assert.Equal(["de", "en", "es", "fr", "it", "pt"], Assert.Single(engines, e => e.Id == "pocket").Languages);
        Assert.All(engines.Where(e => e.Id != "pocket"), e => Assert.Empty(e.Languages));
    }
}
