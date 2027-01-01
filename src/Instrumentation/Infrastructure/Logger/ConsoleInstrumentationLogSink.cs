using System;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Logger;

/// <summary>Destination that writes to standard output. In a browser (WASM), it appears in the console of the developer tools.</summary>
internal sealed class ConsoleInstrumentationLogSink(TimeProvider timeProvider) : IInstrumentationLogSink
{
    public void Write(InstrumentationLogLevel level, string category, string message, Exception? exception)
    {
        var line = InstrumentationLogLine.Format(timeProvider.GetLocalNow(), level, category, message, exception);
        try
        {
            // Console.Out is already synchronized, so lines do not get mixed even when written concurrently
            Console.Out.WriteLine(line);
        }
#pragma warning disable RTD1801 // If standard output is closed, no log is output (carries no observed facts)
        catch
#pragma warning restore RTD1801
        {
        }
    }
}
