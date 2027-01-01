using RealtimeDebugger.Observation.Public.TraceValueExpressions;

namespace RealtimeDebugger.Observation.Public.ObservationConfiguration;

/// <summary>Applied Report: what the debuggee returns asynchronously, per build, after it has finished applying the configuration.</summary>
/// <param name="RunId">Run that applied it.</param>
/// <param name="BuildId">Build that applied it.</param>
/// <param name="ProjectStableKey">Key of the project that applied it.</param>
/// <param name="Revision">Configuration revision this build of the run has finished applying. Statement executions that start after this can be read are observed with this revision or later. Needs a debuggee round trip, so may lag right after a change.</param>
/// <param name="AppliedTickSeq">Number of the last tick numbered when applying finished (0 if none). A guide. Ticks 2 or more after this were taken only with the configuration of this revision or later.</param>
/// <param name="WatchExpressionResults">Compile result per Watch Expression. Empty for a build with no Watch Expression.</param>
[Governance.ExternalShape]
public sealed record ObservationConfigurationAppliedReport(
    Guid RunId,
    Guid BuildId,
    string ProjectStableKey,
    long Revision,
    ulong AppliedTickSeq,
    IReadOnlyList<TraceValueExpressionCompilationResult> WatchExpressionResults);
