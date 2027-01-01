namespace RealtimeDebugger.Observation.Application.ObservationConfiguration;

/// <summary>Configuration content to send for one project (already bound).</summary>
/// <param name="LocalsNotRecordedBits">Tracepoints that do not capture Locals (the same form as <paramref name="TracepointBits"/>).</param>
internal sealed record ProjectObservationConfigurationPayload(
    Guid BuildId,
    int[] TracepointBits,
    int[] LocalsNotRecordedBits,
    IReadOnlyList<WatchExpressionBinding> WatchExpressions,
    IReadOnlyList<WaitPointBinding> WaitPoints);
