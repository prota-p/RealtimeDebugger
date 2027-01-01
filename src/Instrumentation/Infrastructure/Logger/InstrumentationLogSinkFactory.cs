using System;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Logger;

/// <summary>Decides the destination of the instrumentation log from an environment variable. If not specified, there is no destination (nothing is output).</summary>
internal static class InstrumentationLogSinkFactory
{
    /// <summary>Destination: a file path or <see cref="ConsoleValue"/> (standard output).</summary>
    public const string EnvironmentVariable = "RTD_INSTRUMENTATION_LOG";

    public const string ConsoleValue = "console";

    public static IInstrumentationLogSink? FromEnvironment(TimeProvider timeProvider, Func<string, string?>? environmentVariableReader = null)
    {
        var read = environmentVariableReader ?? Environment.GetEnvironmentVariable;
        var value = read(EnvironmentVariable)?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return string.Equals(value, ConsoleValue, StringComparison.OrdinalIgnoreCase)
            ? new ConsoleInstrumentationLogSink(timeProvider)
            : FileInstrumentationLogSink.TryOpen(value!, timeProvider);
    }
}
