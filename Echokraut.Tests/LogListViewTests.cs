using System;
using System.Collections.Generic;
using System.Linq;
using Echokraut.Helper.Functional;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;
using Xunit;

namespace Echokraut.Tests;

public class LogListViewTests
{
    private static readonly DateTime Base = new(2026, 12, 5, 14, 3, 9);

    private static LogMessage Log(string message, LogType type = LogType.Info, int? id = 7, string method = "Run", int second = 0)
        => new()
        {
            Message = message,
            Method = method,
            Type = type,
            TimeStamp = Base.AddSeconds(second),
            EventId = id is { } value ? new EchoEventId(value, TextSource.None) : null!,
        };

    private static List<string> Messages(IEnumerable<LogMessage> logs) => logs.Select(l => l.Message).ToList();

    private static List<string> FilterAll(IEnumerable<LogMessage> logs, string? method = null, string? message = null, string? id = null)
        => Messages(LogListView.Filter(logs, true, true, true, method, message, id));

    [Fact]
    public void Filter_HidesDebug_WhenShowDebugOff()
    {
        var logs = new[] { Log("info"), Log("debug", LogType.Debug), Log("error", LogType.Error) };
        Assert.Equal(new[] { "info", "error" }, Messages(LogListView.Filter(logs, false, true, true, null, null, null)));
    }

    [Fact]
    public void Filter_HidesError_WhenShowErrorOff()
    {
        var logs = new[] { Log("info"), Log("debug", LogType.Debug), Log("error", LogType.Error) };
        Assert.Equal(new[] { "info", "debug" }, Messages(LogListView.Filter(logs, true, false, true, null, null, null)));
    }

    [Fact]
    public void Filter_HidesId0_ButKeepsEntriesWithoutEventId()
    {
        var logs = new[] { Log("zero", id: 0), Log("seven", id: 7), Log("none", id: null) };
        Assert.Equal(new[] { "seven", "none" }, Messages(LogListView.Filter(logs, true, true, false, null, null, null)));
    }

    [Fact]
    public void Filter_ShowsId0_WhenShowId0On()
    {
        var logs = new[] { Log("zero", id: 0), Log("seven", id: 7) };
        Assert.Equal(new[] { "zero", "seven" }, FilterAll(logs));
    }

    [Fact]
    public void Filter_ByMethod_IgnoresCase()
    {
        var logs = new[] { Log("a", method: "PlayVoice"), Log("b", method: "Generate") };
        Assert.Equal(new[] { "a" }, FilterAll(logs, method: "playv"));
    }

    [Fact]
    public void Filter_ByMessage_IgnoresCase()
    {
        var logs = new[] { Log("Backend Ready"), Log("queue empty") };
        Assert.Equal(new[] { "Backend Ready" }, FilterAll(logs, message: "READY"));
    }

    [Fact]
    public void Filter_ById_MatchesSubstring()
    {
        var logs = new[] { Log("a", id: 123), Log("b", id: 45), Log("c", id: 230) };
        Assert.Equal(new[] { "a", "c" }, FilterAll(logs, id: "23"));
    }

    [Fact]
    public void Filter_ById_DropsEntriesWithoutEventId()
    {
        var logs = new[] { Log("none", id: null), Log("one", id: 1) };
        Assert.Equal(new[] { "one" }, FilterAll(logs, id: "1"));
    }

    [Fact]
    public void Filter_EmptyTextFilters_KeepEverything()
    {
        var logs = new[] { Log("a"), Log("b", id: null) };
        Assert.Equal(new[] { "a", "b" }, FilterAll(logs, "", "", ""));
    }

    [Fact]
    public void Filter_NoMatch_ReturnsEmpty()
        => Assert.Empty(FilterAll(new[] { Log("a") }, message: "zzz"));

    [Fact]
    public void Filter_OrdersByTimestamp()
    {
        var logs = new[] { Log("third", second: 30), Log("first", second: 1), Log("second", second: 2) };
        Assert.Equal(new[] { "first", "second", "third" }, FilterAll(logs));
    }

    [Fact]
    public void Time_UsesHoursMinutesSeconds()
        => Assert.Equal("14:03:09", LogListView.Time(Log("a")));

    [Fact]
    public void Title_EmptyMethod_IsDash()
        => Assert.Equal("-", LogListView.Title(Log("a", method: "")));

    [Fact]
    public void Title_Method_IsMethod()
        => Assert.Equal("Run", LogListView.Title(Log("a")));

    [Fact]
    public void FullText_WithEventId_HasIdInBrackets()
        => Assert.Equal("14:03:09  Run  [7]\nline one\nline two", LogListView.FullText(Log("line one\nline two")));

    [Fact]
    public void FullText_WithoutEventId_OmitsId()
        => Assert.Equal("14:03:09  -\nhello", LogListView.FullText(Log("hello", id: null, method: "")));
}
