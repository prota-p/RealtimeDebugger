using Microsoft.Extensions.Logging;

namespace RealtimeDebugger.Tests.Unit.Observation.Support;

/// <summary>
/// Makes logs at <paramref name="minLevel"/> or above fail only the first <paramref name="failures"/> times. Reproduces a failure of a log provider
/// (Microsoft.Extensions.Logging throws the exception of the provider to the caller). When a log inside a catch throws, the exception escapes to the outer loop.
/// </summary>
internal sealed class FailingLogger<T>(LogLevel minLevel, int failures) : ILogger<T>
{
    private int _remaining = failures;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (logLevel >= minLevel && Interlocked.Decrement(ref _remaining) >= 0)
        {
            throw new InvalidOperationException("Simulated logging failure.");
        }
    }
}
