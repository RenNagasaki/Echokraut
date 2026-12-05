using System.Linq;
using Dalamud.Game;
using Echokraut.Localization;
using Echokraut.Windows.Native;
using Xunit;

namespace Echokraut.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LocOverrideCollection
{
    public const string Name = "Loc override (global language)";
}

[Collection(LocOverrideCollection.Name)]
public class NativeConfigWindowLogTabsTests
{
    private static string[] Labels() =>
        Enumerable.Range(0, NativeConfigWindow.LogTabCount).Select(NativeConfigWindow.LogTabLabel).ToArray();

    [Theory]
    [InlineData(ClientLanguage.German, "Allgemein", "Dialog", "Kampf", "Chat", "Sprechblasen", "Zwischensequenz", "Auswahl", "Backend")]
    [InlineData(ClientLanguage.French, "Général", "Dialogue", "Combat", "Chat", "Bulles", "Cinématique", "Choix", "Backend")]
    public void LogTabLabels_FollowThePluginLanguage(ClientLanguage lang, params string[] expected)
    {
        using (Loc.Override(lang))
            Assert.Equal(expected, Labels());
    }

    [Fact]
    public void LogTabLabels_InEnglish_StayTheEnglishTexts()
    {
        using (Loc.Override(ClientLanguage.English))
            Assert.Equal(new[] { "General", "Dialogue", "Battle", "Chat", "Bubbles", "Cutscene", "Choice", "Backend" }, Labels());
    }

    [Fact]
    public void LogTabLabels_AreTranslatedForEveryPluginLanguage()
    {
        using (Loc.Override(ClientLanguage.English))
            LocAssert.Translated(Labels());
    }
}
