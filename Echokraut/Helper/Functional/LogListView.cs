using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Echotools.Logging.DataClasses;
using Echotools.Logging.Enums;

namespace Echokraut.Helper.Functional;

/// <summary>
/// What the Logs tab shows: which entries pass the visibility and text filters, and the texts of a row and of the
/// full-text popup.
/// </summary>
internal static class LogListView
{
    public static List<LogMessage> Filter(
        IEnumerable<LogMessage> logs, bool showDebug, bool showError, bool showId0,
        string? method, string? message, string? id)
    {
        var filtered = logs;
        if (!showDebug) filtered = filtered.Where(log => log.Type != LogType.Debug);
        if (!showError) filtered = filtered.Where(log => log.Type != LogType.Error);
        if (!showId0) filtered = filtered.Where(log => log.EventId?.Id != 0);

        if (!string.IsNullOrEmpty(method))
            filtered = filtered.Where(log => (log.Method ?? "").Contains(method, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(message))
            filtered = filtered.Where(log => (log.Message ?? "").Contains(message, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(id))
            filtered = filtered.Where(log => log.EventId != null && Id(log).Contains(id, StringComparison.Ordinal));

        return filtered.OrderBy(log => log.TimeStamp).ToList();
    }

    public static string Time(LogMessage log) => log.TimeStamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public static string Title(LogMessage log) => string.IsNullOrWhiteSpace(log.Method) ? "-" : log.Method;

    public static string Id(LogMessage log) => log.EventId?.Id.ToString(CultureInfo.InvariantCulture) ?? "";

    public static string FullText(LogMessage log)
    {
        var head = log.EventId == null
            ? $"{Time(log)}  {Title(log)}"
            : $"{Time(log)}  {Title(log)}  [{Id(log)}]";
        return $"{head}\n{log.Message}";
    }
}
