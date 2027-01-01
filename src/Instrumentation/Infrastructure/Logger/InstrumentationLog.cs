using System;
using System.Runtime.CompilerServices;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Logger;

/// <summary>Logger held by the parts of the instrumentation. Holds the name of the part (category) and the destination. Does nothing if there is no destination.</summary>
/// <remarks>
/// Our own logger, so as not to bring Microsoft.Extensions.Logging into the user's app. Messages are written as interpolated strings (<see cref="InstrumentationLogMessage"/>).
/// </remarks>
internal sealed class InstrumentationLog
{
    /// <summary>Logger that writes nothing (for tests, and the default without a destination).</summary>
    public static readonly InstrumentationLog Disabled = new InstrumentationLog(string.Empty, sink: null);

    private readonly string _category;
    private readonly IInstrumentationLogSink? _sink;

    public InstrumentationLog(string category, IInstrumentationLogSink? sink)
    {
        _category = category;
        _sink = sink;
    }

    public bool IsEnabled => _sink != null;

    public void Debug(string message) => Write(InstrumentationLogLevel.Debug, message, exception: null);

    public void Debug([InterpolatedStringHandlerArgument("")] InstrumentationLogMessage message)
        => Write(InstrumentationLogLevel.Debug, message, exception: null);

    public void Information(string message) => Write(InstrumentationLogLevel.Information, message, exception: null);

    public void Information([InterpolatedStringHandlerArgument("")] InstrumentationLogMessage message)
        => Write(InstrumentationLogLevel.Information, message, exception: null);

    public void Warning(string message) => Write(InstrumentationLogLevel.Warning, message, exception: null);

    public void Warning([InterpolatedStringHandlerArgument("")] InstrumentationLogMessage message)
        => Write(InstrumentationLogLevel.Warning, message, exception: null);

    public void Warning(Exception exception, string message) => Write(InstrumentationLogLevel.Warning, message, exception);

    public void Warning(Exception exception, [InterpolatedStringHandlerArgument("")] InstrumentationLogMessage message)
        => Write(InstrumentationLogLevel.Warning, message, exception);

    public void Error(Exception exception, string message) => Write(InstrumentationLogLevel.Error, message, exception);

    public void Error(Exception exception, [InterpolatedStringHandlerArgument("")] InstrumentationLogMessage message)
        => Write(InstrumentationLogLevel.Error, message, exception);

    public void Error([InterpolatedStringHandlerArgument("")] InstrumentationLogMessage message)
        => Write(InstrumentationLogLevel.Error, message, exception: null);

    /// <summary>For when the caller chooses the severity (such as writing the same failure with different severities in normal operation and while stopping).</summary>
    public void Log(InstrumentationLogLevel level, Exception? exception, string message) => Write(level, message, exception);

    private void Write(InstrumentationLogLevel level, InstrumentationLogMessage message, Exception? exception)
    {
        if (_sink != null)
        {
            _sink.Write(level, _category, message.ToString(), exception);
        }
    }

    private void Write(InstrumentationLogLevel level, string message, Exception? exception)
        => _sink?.Write(level, _category, message, exception);
}
