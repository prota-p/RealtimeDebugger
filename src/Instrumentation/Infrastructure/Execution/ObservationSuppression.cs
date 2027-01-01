using System;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Execution;

/// <summary>Thread-local scope mechanism that suppresses observation recording by instrumented code re-entered from observation processing (TraceHit summary formatting, Inspect evaluation).</summary>
/// <remarks>
/// The user's getters / ToString() called by capture / Inspect may be instrumented, so without suppression
/// the observation would pollute Execution Activity, TraceHit, and the Latest Trace Value Snapshot.
/// AsyncLocal is not used: so that suppression does not flow into asynchronous work started by the user, and the cost of the hot path of all statements does not increase.
/// </remarks>
internal static class ObservationSuppression
{
    [ThreadStatic]
    private static bool _isSuppressed;

    /// <summary>Whether observation recording is currently suppressed on the current thread.</summary>
    public static bool IsSuppressed => _isSuppressed;

    /// <summary>Enters a suppression scope. Must be called on the thread that actually calls user code, and exited with using.</summary>
    public static Scope Enter()
    {
        var previous = _isSuppressed;
        _isSuppressed = true;
        return new Scope(previous);
    }

    /// <summary>Scope that restores the suppression state at the time of Enter. Even when nested, the end of the inner one does not release the outer suppression.</summary>
    /// <remarks>As long as it is used with using var, Dispose is called directly on the concrete type, and no boxing through IDisposable occurs.</remarks>
    internal readonly struct Scope : IDisposable
    {
        private readonly bool _previous;

        internal Scope(bool previous)
        {
            _previous = previous;
        }

        public void Dispose()
        {
            _isSuppressed = _previous;
        }
    }
}
