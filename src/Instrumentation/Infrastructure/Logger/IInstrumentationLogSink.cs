using System;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Logger;

/// <summary>Destination of the instrumentation log. Never throws even if it cannot write (never stops the user's app).</summary>
internal interface IInstrumentationLogSink
{
    void Write(InstrumentationLogLevel level, string category, string message, Exception? exception);
}
