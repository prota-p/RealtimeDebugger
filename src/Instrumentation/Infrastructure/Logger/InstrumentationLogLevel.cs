namespace RealtimeDebugger.Instrumentation.Infrastructure.Logger;

/// <summary>Severity of the instrumentation log. The destination writes everything at Debug and above (there is no level switch).</summary>
internal enum InstrumentationLogLevel
{
    Debug,
    Information,
    Warning,
    Error,
}
