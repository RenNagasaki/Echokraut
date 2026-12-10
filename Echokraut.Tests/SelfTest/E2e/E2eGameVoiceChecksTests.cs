using Echokraut.Services;
using Echokraut.Services.SelfTest.E2e;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

public class E2eGameVoiceChecksTests
{
    private const string Embedded = """
        { "version": 1, "_comment": "x", "genericNames": [ "???" ], "ignoredTokens": [], "characters": [
          { "id": "graha-tia", "displayName": "G'raha Tia", "tokens": [ "mysteryvoice" ] },
          { "id": "vrtra", "displayName": "Vrtra", "tokens": [ "vritra" ] } ] }
        """;

    private static string Export(string characters, int version = 1) =>
        $$"""{ "version": {{version}}, "genericNames": [ "???" ], "ignoredTokens": [], "characters": [ {{characters}} ] }""";

    [Theory]
    [InlineData(true, GameVoiceAvailability.Available)]
    [InlineData(false, GameVoiceAvailability.ServerUnsupported)]
    [InlineData(null, GameVoiceAvailability.ServerUnsupported)]
    public void ExpectedAvailability_OnlyAnExplicitTrueIsAvailable(bool? inline, GameVoiceAvailability expected) =>
        Assert.Equal(expected, E2eGameVoiceChecks.ExpectedAvailability(inline));

    [Fact]
    public void CharacterExport_InTheResourceFormat_WithTheOwnPrefixStripped_Passes()
    {
        var json = Export("""
            { "id": "graha-tia", "tokens": [ "mysteryvoice" ] },
            { "id": "thancred", "names": [ "Thancred" ], "tokens": [ "thancred" ] },
            { "id": "vrtra", "tokens": [ "vritra" ] }
            """);
        var (problems, detail) = E2eGameVoiceChecks.JudgeCharacterExport(json, Embedded, "THANCRED", "u-thancred");
        Assert.Empty(problems);
        Assert.Equal("export 3 characters (resource 2), thancred -> thancred", detail);
    }

    [Fact]
    public void CharacterExport_Unsorted_Duplicated_LosingAResourceCharacter_AndWrongVersion_ListsEach()
    {
        var json = Export("""
            { "id": "thancred", "tokens": [ "thancred" ] },
            { "id": "thancred", "tokens": [] },
            { "id": "graha-tia", "tokens": [ "mysteryvoice" ] }
            """, version: 2);
        var (problems, _) = E2eGameVoiceChecks.JudgeCharacterExport(json, Embedded, "thancred", "thancred");
        Assert.Equal(new[]
        {
            "version 2, resource has 1",
            "id(s) twice: thancred",
            "characters not sorted by id",
            "resource character(s) missing from the export: vrtra",
        }, problems);
    }

    [Fact]
    public void CharacterExport_TokenInAnotherOrSeveralOrNoCharacter_Fails()
    {
        var other = Export("""
            { "id": "graha-tia", "tokens": [ "mysteryvoice", "thancred" ] },
            { "id": "vrtra", "tokens": [ "vritra" ] }
            """);
        Assert.Equal(new[] { "thancred exported in graha-tia, assigned to u-thancred" },
            E2eGameVoiceChecks.JudgeCharacterExport(other, Embedded, "thancred", "u-thancred").Problems);

        var twice = Export("""
            { "id": "graha-tia", "tokens": [ "mysteryvoice", "thancred" ] },
            { "id": "thancred", "tokens": [ "thancred" ] },
            { "id": "vrtra", "tokens": [ "vritra" ] }
            """);
        Assert.Equal(new[] { "thancred exported in 2 characters: graha-tia, thancred" },
            E2eGameVoiceChecks.JudgeCharacterExport(twice, Embedded, "thancred", "thancred").Problems);

        var missing = Export("""{ "id": "graha-tia", "tokens": [ "mysteryvoice" ] }, { "id": "vrtra", "tokens": [ "vritra" ] }""");
        Assert.Equal(new[] { "assigned token thancred not in the export" },
            E2eGameVoiceChecks.JudgeCharacterExport(missing, Embedded, "thancred", "thancred").Problems);
    }

    [Fact]
    public void CharacterExport_MissingTopLevelField_AndBrokenJson_Fail()
    {
        Assert.Contains("top-level field(s) missing: version, genericNames, ignoredTokens",
            E2eGameVoiceChecks.JudgeCharacterExport("""{ "characters": [] }""", Embedded, "x", "x").Problems);
        Assert.StartsWith("export is not valid JSON",
            Assert.Single(E2eGameVoiceChecks.JudgeCharacterExport("{", Embedded, "x", "x").Problems));
    }

    [Fact]
    public void UnmatchedReport_Complete_Passes()
    {
        var json = """
            { "Version": 1, "Language": "DE", "Unmatched": [ { "Token": "a", "Clips": 9 }, { "Token": "b", "Clips": 2 } ],
              "Ambiguous": [ { "Token": "c", "Clips": 1 } ], "SeenWithoutToken": [ "Bob" ] }
            """;
        var (problems, detail) = E2eGameVoiceChecks.JudgeUnmatchedReport(json, "DE");
        Assert.Empty(problems);
        Assert.Equal("report DE: 2 unmatched, 1 ambiguous, 1 seen without token", detail);
    }

    [Fact]
    public void UnmatchedReport_WrongLanguage_Unsorted_EmptyEntries_OrMissing_Fail()
    {
        var json = """{ "Version": 1, "Language": "EN", "Unmatched": [ { "Token": "a", "Clips": 1 }, { "Token": "", "Clips": 3 } ] }""";
        Assert.Equal(new[] { "report language EN, expected DE", "entries without token or clips: 1", "unmatched not sorted by clip count" },
            E2eGameVoiceChecks.JudgeUnmatchedReport(json, "DE").Problems);
        Assert.Equal(new[] { "matching report missing or empty" }, E2eGameVoiceChecks.JudgeUnmatchedReport(null, "DE").Problems);
    }

    [Fact]
    public void SplitSuggestions_WithTheMeasuredBoundaries_Pass()
    {
        var json = """
            { "version": 1, "characters": [
              { "id": "yshtola", "displayName": "Y'shtola", "splits": [ { "language": "DE", "boundaryPatches": [ "06100" ] } ] },
              { "id": "hydaelyn", "displayName": "Hydaelyn", "splits": [ { "language": "DE", "boundaryPatches": [ "06000" ] } ] },
              { "id": "thancred", "displayName": "Thancred", "splits": [ { "language": "EN", "boundaryPatches": [ "05000" ] } ] } ] }
            """;
        var (problems, detail) = E2eGameVoiceChecks.JudgeSplitSuggestions(json, "DE");
        Assert.Empty(problems);
        Assert.Equal("2 suggestion(s): yshtola 06100, hydaelyn 06000", detail);
    }

    [Fact]
    public void SplitSuggestions_MissingOrWrongPatch_AndAFalseBoundary_Fail()
    {
        var json = """
            { "version": 1, "characters": [
              { "id": "yshtola", "displayName": "Y'shtola", "splits": [ { "language": "DE", "boundaryPatches": [ "06010" ] } ] },
              { "id": "c-1", "displayName": "Alphinaud", "splits": [ { "language": "DE", "boundaryPatches": [ "04000" ] } ] } ] }
            """;
        Assert.Equal(new[]
        {
            "no yshtola boundary at 06100 (found 06010)",
            "no hydaelyn boundary at 06000 (no entry)",
            "false boundary for alphinaud at 04000",
        }, E2eGameVoiceChecks.JudgeSplitSuggestions(json, "DE").Problems);
    }

    [Fact]
    public void SplitSuggestions_OtherLanguage_HasNoExpectation() =>
        Assert.Empty(E2eGameVoiceChecks.JudgeSplitSuggestions("""{ "version": 1, "characters": [] }""", "EN").Problems);
}
