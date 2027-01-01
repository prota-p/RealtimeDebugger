namespace RealtimeDebugger.Instrumentation.Config;

/// <summary>Settings for the bounded asynchronous evaluation of Inspect.</summary>
internal sealed class InspectEvaluationOptions
{
    /// <summary>Limit on the Inspect evaluations run concurrently in the debuggee. Anything over it does not wait; EvaluationBusy is returned immediately.</summary>
    public int MaxConcurrentEvaluations { get; set; } = 4;

    /// <summary>Time limit for the Capture Context to start the evaluation callback. User code that has started is not interrupted.</summary>
    public int EvaluationStartTimeoutMs { get; set; } = 1_000;
}
