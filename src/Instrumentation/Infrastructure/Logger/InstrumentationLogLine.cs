using System;
using System.Globalization;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Logger;

/// <summary>Form of one log line: <c>yyyy-MM-dd HH:mm:ss.fff [LVL] part message</c>. An exception starts on the next line.</summary>
internal static class InstrumentationLogLine
{
    public static string Format(DateTimeOffset timestamp, InstrumentationLogLevel level, string category, string message, Exception? exception)
    {
        var line = $"{timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} [{Abbreviate(level)}] {category} {message}";
        return exception == null ? line : line + Environment.NewLine + exception;
    }

    private static string Abbreviate(InstrumentationLogLevel level) => level switch
    {
        InstrumentationLogLevel.Debug => "DBG",
        InstrumentationLogLevel.Information => "INF",
        InstrumentationLogLevel.Warning => "WRN",
        _ => "ERR",
    };
}
