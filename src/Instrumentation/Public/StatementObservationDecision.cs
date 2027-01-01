namespace RealtimeDebugger.Instrumentation.Public;

/// <summary>Decision on observation and waiting when a statement is passed, returned by Emit.</summary>
/// <remarks>
/// Created on every pass on the hot path, so it is a readonly struct that does not allocate.
/// Generated code sees only the branch on ShouldCaptureTraceValues, and passes the applied value of the WaitPoint
/// to ApplyWaitPoint as is (the details of waiting are not exposed to the user assembly).
/// </remarks>
public readonly struct StatementObservationDecision
{
    internal StatementObservationDecision(bool shouldCaptureTraceValues, int waitMilliseconds)
    {
        ShouldCaptureTraceValues = shouldCaptureTraceValues;
        WaitMilliseconds = waitMilliseconds;
    }

    /// <summary>Whether a Trace Value capture (a call to EmitTraceValues) is needed.</summary>
    public bool ShouldCaptureTraceValues { get; }

    /// <summary>Applied value of the WaitPoint. 0 = none, <see cref="System.Threading.Timeout.Infinite"/> = indefinite, positive = finite milliseconds.</summary>
    internal int WaitMilliseconds { get; }
}
