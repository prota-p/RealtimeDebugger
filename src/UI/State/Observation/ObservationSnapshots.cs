using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Domain.Models.Usage;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>Facts of a run that arrived by registration (connection), copied as plain values that can be handled outside the subscription window.</summary>
internal sealed record RunRegistrationSnapshot(
    Guid RunId,
    RunSummary Summary,
    IReadOnlyList<ProjectRegistrationSnapshot> Projects);

/// <summary>Outline metadata of a project that arrived by registration, and where its source is (only those whose Instrumentation Map was read arrive).</summary>
internal sealed record ProjectRegistrationSnapshot(
    Guid BuildId,
    string ProjectName,
    ProjectSourceSnapshot Source,
    ProjectInstrumentationMap InstrumentationMap);

/// <summary>Execution Facts of one tick, copied as plain values that can be handled outside the callback window.</summary>
/// <remarks>
/// <para>
/// <c>ObservationTickUpdate</c> and enumerations obtained from it are valid only during the synchronous execution of the callback.
/// To separate the update rules from that constraint and make them unit-testable, facts are copied here inside the window and then
/// passed to <see cref="ObservationRunStore"/> (the same idea as "copying within the window" on the Observation side).
/// </para>
/// <para>There is one tick number and one real time per run (process). All of its projects are updated by this tick.</para>
/// <para><see cref="Unrecorded"/> is the list of marks of the run as of this tick (a reference to an immutable sequence of Observation; not copied).</para>
/// <para><see cref="Usage"/> is present only when the usage was read at this tick (it is read once per second; <see cref="ObservationRunStore.IsUsageDue"/>).</para>
/// </remarks>
internal sealed record ObservationTickSnapshot(
    Guid RunId,
    int? ProcessId,
    DateTimeOffset RunStartedAt,
    ulong TickSeq,
    DateTimeOffset Timestamp,
    IReadOnlyList<ProjectActivitySnapshot> Projects,
    IReadOnlyList<UnrecordedObservation> Unrecorded,
    UsageReading? Usage = null);

/// <summary>Usage read when copying the tick. If <paramref name="Summary"/> is null, it was read but absent (an ended process, not received yet).</summary>
internal sealed record UsageReading(ObservationUsageSummary? Summary);

/// <summary>Activity of one project within a tick. In addition to the accumulated hits of Layer 1, carries the derived state folded by Observation (differences of Latest Recorded Values, Held, Waited Statements) and the number of losses.</summary>
/// <remarks>
/// The derived state is the current value of Observation itself, and the UI copies it without folding (observation-store.md「観測事実の保持と取り出し」). The elements are immutable values made by tick processing, and
/// by contract (<c>ObservationTickUpdate</c>) they may be taken outside the callback by reference, so they are not copied.
/// </remarks>
internal sealed record ProjectActivitySnapshot(
    Guid BuildId,
    string ProjectName,
    ProjectInstrumentationMap InstrumentationMap,
    IReadOnlyList<FileActivitySnapshot> Files,
    IReadOnlyList<LatestTraceValueChange> LatestTraceValueChanges,
    IReadOnlyDictionary<int, HeldStatement> Held,
    IReadOnlyDictionary<int, WaitedStatement> Waited,
    long LossCount);

/// <summary>Last hit of one file and the last hits of its statements.</summary>
/// <remarks>
/// <para>
/// An empty <see cref="Statements"/> does not mean "no statement was hit". The copying side
/// skips scanning the statements of files with no movement since the previously processed tick (the same decision as the skip rule of
/// <see cref="ObservationRunStore"/>, applied earlier inside the window as a limit on the amount of scanning).
/// </para>
/// <para>
/// It is a struct because one is made per tick for "every file that has ever been hit".
/// As a class, heap allocation would occur per file in a steady tick. Fitting them in the one array behind <see cref="List{T}"/> keeps that property.
/// </para>
/// </remarks>
internal readonly record struct FileActivitySnapshot(
    int FileIndex,
    ulong LastHitSeq,
    IReadOnlyList<StatementHitSnapshot> Statements);

/// <summary>Last hit tick of one statement.</summary>
internal readonly record struct StatementHitSnapshot(int StatementId, ulong LastHitSeq);
