using System;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Echokraut.Services.SelfTest.E2e;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Xunit;

namespace Echokraut.Tests.SelfTest.E2e;

public class E2eRefusalChecksTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ek-refusal-" + Guid.NewGuid().ToString("N"));

    public E2eRefusalChecksTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static LogMessage Log(LogType type, string message) =>
        new() { Type = type, Message = message, Method = "m", EventId = new EchoEventId(7, TextSource.Backend) };

    private const string Refused = "Generation refused: 422 Unprocessable Entity: omnivoice.no_ref_text";

    [Fact]
    public void Judge_AsrOn_AudioAndTranscript_IsNull()
    {
        Assert.Null(E2eRefusalChecks.Judge(48_000, transcriptWritten: true, [Log(LogType.Info, "ok")], expectRefusal: false));
    }

    [Fact]
    public void Judge_AsrOn_NoAudioNoTranscript_NamesBoth()
    {
        Assert.Equal("no audio although the wrapper transcribes a sample without transcript by default; " +
                     "the wrapper wrote no transcript next to the sample",
            E2eRefusalChecks.Judge(0, transcriptWritten: false, [], expectRefusal: false));
    }

    [Fact]
    public void Judge_AsrOff_WarningRefusalNoAudio_IsNull()
    {
        Assert.Null(E2eRefusalChecks.Judge(0, false, [Log(LogType.Warning, Refused)], expectRefusal: true));
    }

    [Fact]
    public void Judge_AsrOff_RefusalLoggedAsError_IsNamedTwice()
    {
        var problem = E2eRefusalChecks.Judge(0, false, [Log(LogType.Error, Refused)], expectRefusal: true);

        Assert.Equal($"refusal logged as Error: '{Refused}'; 1 Error entry: '{Refused}'", problem);
    }

    [Fact]
    public void Judge_AsrOff_AudioCameBackAndNoRefusal_AreNamed()
    {
        Assert.Equal("audio came back (1200 bytes) although the sample has no transcript; no Warning 'refused: 422' in the generation's log",
            E2eRefusalChecks.Judge(1200, false, [], expectRefusal: true));
    }

    [Fact]
    public void Judge_A500Refusal_IsNot422()
    {
        var problem = E2eRefusalChecks.Judge(0, false, [Log(LogType.Warning, "Generation refused: 500 Internal Server Error")], expectRefusal: true);

        Assert.Equal("refusal logged as Warning: 'Generation refused: 500 Internal Server Error'", problem);
    }

    [Fact]
    public void WithAsr_SetsOnlyTheFlag_AndKeepsEveryOtherValue()
    {
        const string config = """{"port": 7851, "asr_for_missing_ref_text": true, "engines": {"omnivoice": {"deps": ["a"]}}}""";

        var changed = JsonNode.Parse(E2eRefusalChecks.WithAsr(config, enabled: false))!.AsObject();

        Assert.False(changed[E2eRefusalChecks.AsrKey]!.GetValue<bool>());
        Assert.Equal(7851, changed["port"]!.GetValue<int>());
        Assert.Equal("a", changed["engines"]!["omnivoice"]!["deps"]![0]!.GetValue<string>());
    }

    [Fact]
    public void WithAsr_AddsTheFlagWhenMissing()
    {
        var changed = JsonNode.Parse(E2eRefusalChecks.WithAsr("{}", enabled: false))!.AsObject();

        Assert.False(changed[E2eRefusalChecks.AsrKey]!.GetValue<bool>());
    }

    [Fact]
    public void WithAsr_NotAnObject_Throws()
    {
        Assert.Throws<FormatException>(() => E2eRefusalChecks.WithAsr("[1, 2]", enabled: false));
    }

    [Fact]
    public void ConfigEncoding_WritesNoBom()
    {
        var path = Path.Combine(_dir, "config.json");
        File.WriteAllText(path, "{}", E2eRefusalChecks.ConfigEncoding);

        Assert.Equal(Encoding.ASCII.GetBytes("{}"), File.ReadAllBytes(path));
    }

    [Fact]
    public void SourceSample_FirstTopLevelWavWithNonEmptyTranscript_NotAnOwnCopyNorSubfolder()
    {
        File.WriteAllText(Path.Combine(_dir, "Aa.wav"), "x");
        File.WriteAllText(Path.Combine(_dir, "Aa.txt"), "");
        File.WriteAllText(Path.Combine(_dir, "Bb.wav"), "x");
        File.WriteAllText(Path.Combine(_dir, "Bb.txt"), "Hello there.");
        File.WriteAllText(Path.Combine(_dir, "EkE2E_x.wav"), "x");
        File.WriteAllText(Path.Combine(_dir, "EkE2E_x.txt"), "copy");
        Directory.CreateDirectory(Path.Combine(_dir, "de"));
        File.WriteAllText(Path.Combine(_dir, "de", "A0.wav"), "x");
        File.WriteAllText(Path.Combine(_dir, "de", "A0.txt"), "Hallo.");

        Assert.Equal(Path.Combine(_dir, "Bb.wav"), E2eRefusalChecks.SourceSample(_dir, "EkE2E_"));
    }

    [Fact]
    public void SourceSample_NoneOrMissingFolder_IsNull()
    {
        File.WriteAllText(Path.Combine(_dir, "Aa.wav"), "x");

        Assert.Null(E2eRefusalChecks.SourceSample(_dir, "EkE2E_"));
        Assert.Null(E2eRefusalChecks.SourceSample(Path.Combine(_dir, "missing"), "EkE2E_"));
    }
}
