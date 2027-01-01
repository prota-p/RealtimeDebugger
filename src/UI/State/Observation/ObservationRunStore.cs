using System.Collections.Concurrent;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Rules that hold Execution Facts in the run dimension and update them with arriving facts.
/// </summary>
/// <remarks>
/// Knows neither <c>DebuggerHost</c> nor the subscription mechanism; the input is only already copied plain values (<see cref="RunRegistrationSnapshot"/> /
/// <see cref="ObservationTickSnapshot"/>). Separated from the subscription adapter (<see cref="SharedObservationState"/>) to keep the update rules,
/// the most fragile in the UI layer, unit-testable without DI. Each operation returns "what changed", and
/// the subscription adapter puts it in a notification.
/// </remarks>
internal sealed class ObservationRunStore
{
    private readonly ConcurrentDictionary<Guid, RunState> _runs = new();

    // Build → kind → latest Binding Report. A report does not depend on a run (it can arrive before registration), so it is held by build and
    // matched when the project appears. The writer is the single subscription on the observation thread, but tick and binding are separate events, so the dictionaries are concurrent.
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<ObservationConfigurationKind, BindingReportSnapshot>> _bindingsByBuild = new();

    /// <summary>In start order (newer runs last). Ended runs also stay.</summary>
    public IReadOnlyList<RunState> Runs =>
        [.. _runs.Values.OrderBy(run => run.StartedAt).ThenBy(run => run.ProcessId)];

    public RunState? FindRun(Guid runId) => _runs.TryGetValue(runId, out var run) ? run : null;

    public ObservationChange ApplyRegistration(RunRegistrationSnapshot registration)
    {
        var run = _runs.GetOrAdd(registration.RunId, runId => new RunState(runId, registration.Summary));

        // Always apply to an existing run too. If a tick arrives before registration, a run with an empty Run Summary is created
        // (the store subscribes and then calls SyncFromHost; a tick that arrives in between does not know the registration), so
        // unless it is overwritten by registration = the only source of the Run Summary, the empty display name becomes permanent.
        run.ApplySummary(registration.Summary);

        // A reconnection after a brief disconnection is notified again with the same RunId. If already marked as ended, return it to alive.
        run.MarkRunning();

        foreach (var project in registration.Projects)
        {
            var state = run.GetOrAddProject(
                project.BuildId,
                () => new RunProjectState(project.BuildId, project.ProjectName, project.InstrumentationMap, project.Source));

            // Registration is also the only source of where the source is. Fills in here a project created because a tick arrived first (its location is provisional).
            state.ApplySource(project.Source);
            ApplyKnownBindings(state);
        }

        // Reconnection releases all Held. In the fail-open release when the debugger disconnects, delivery of Release is best-effort and may not arrive, and
        // if only Enter remains, it is "shown as held while actually running". Start over from the next Enter (a missing fact is resolved toward "should have been released").
        run.ClearHeld();

        return new ObservationChange(ObservationChangeKind.RunRegistered, registration.RunId);
    }

    /// <param name="resolveProjectSource">
    /// Where the source is, needed only when a project is newly created. Not called for a tick of an existing project.
    /// </param>
    public ObservationChange ApplyTick(ObservationTickSnapshot tick, Func<Guid, ProjectSourceSnapshot> resolveProjectSource)
    {
        // A tick does not carry the Run Summary. If it arrives before registration, a provisional run is created, and
        // the registration that arrives later fills it with ApplySummary (resolved toward missing nothing).
        var run = _runs.GetOrAdd(
            tick.RunId,
            runId => new RunState(runId, RunSummary.Provisional(tick.ProcessId, tick.RunStartedAt)));

        var previousTickSeq = run.TickSeq;

        foreach (var activity in tick.Projects)
        {
            var project = run.GetOrAddProject(
                activity.BuildId,
                () => new RunProjectState(
                    activity.BuildId,
                    activity.ProjectName,
                    activity.InstrumentationMap,
                    resolveProjectSource(activity.BuildId)));

            ApplyKnownBindings(project);
            // Copy the values first. If the tick at which it ran were copied first, a renderer reading midway would briefly see "executed but the value was not taken" (LatestValueStatusOf).
            ApplyLatestValueChanges(project, activity.LatestTraceValueChanges);
            ApplyActivity(project, activity, previousTickSeq);
            project.ApplyHeld(activity.Held);
            project.ApplyWaited(activity.Waited);
            project.AddLoss(activity.LossCount);
        }

        // The marks of the run (facts that do not disappear) are copied from the list in Observation as is.
        run.ApplyUnrecorded(tick.Unrecorded);

        if (tick.Usage is { } usage)
        {
            run.ApplyUsage(usage.Summary, tick.Timestamp);
        }

        // Write the hits of all projects before advancing the tick (the reason for the order is in the remarks of RunState.AdvanceTick).
        run.AdvanceTick(tick.TickSeq, tick.Timestamp);

        return new ObservationChange(ObservationChangeKind.Tick, tick.RunId);
    }

    /// <summary>Takes in a Binding Report of configuration and applies it to the projects of all runs that have the build.</summary>
    /// <remarks>Runs of the same build share the same report (reports are raised per Project × Build; do not invent aggregation semantics).</remarks>
    public ObservationChange ApplyBindingReport(BindingReportSnapshot report)
    {
        var byKind = _bindingsByBuild.GetOrAdd(report.BuildId, _ => new ConcurrentDictionary<ObservationConfigurationKind, BindingReportSnapshot>());
        byKind.AddOrUpdate(report.Kind, report, (_, current) => current.Revision >= report.Revision ? current : report);

        foreach (var run in _runs.Values)
        {
            run.FindProject(report.BuildId)?.ApplyBinding(report);
        }

        return new ObservationChange(ObservationChangeKind.BindingReported, Guid.Empty, report.BuildId);
    }

    /// <summary>Takes compile feedback of Watch Expressions into the addressed run × project.</summary>
    /// <remarks>Feedback is addressed to run × build and, unlike a binding, is not shared with other runs. If there is no addressee (unknown run or project) or the revision is old, it is discarded and null is returned.</remarks>
    public ObservationChange? ApplyCompilationFeedback(ObservationConfigurationAppliedReport feedback)
    {
        var project = FindRun(feedback.RunId)?.FindProject(feedback.BuildId);
        if (project is null || !project.ApplyCompilationFeedback(feedback))
        {
            return null;
        }

        return new ObservationChange(ObservationChangeKind.CompilationFeedbackReceived, feedback.RunId, feedback.BuildId);
    }

    /// <summary>Takes one `Screenshot Coverage` into the addressed run.</summary>
    /// <remarks>A notification addressed to an unknown run (e.g. a run that ended before the store subscribed) or whose value has not changed is discarded and null is returned.</remarks>
    public ObservationChange? ApplyScreenshotCoverage(ScreenshotCoverageChanged change)
    {
        var run = FindRun(change.Key.RunId);
        if (run is null || !run.ApplyScreenshotCoverage(change.Key, change.Coverage))
        {
            return null;
        }

        return new ObservationChange(ObservationChangeKind.ScreenshotCoverageChanged, change.Key.RunId);
    }

    /// <summary>Treats the run named by the end notification as ended.</summary>
    /// <remarks>
    /// Never match by pid. A pid is unique only within a machine and is reused, so in multi-machine observation
    /// a live run on another machine would be caught up in it.
    /// </remarks>
    /// <returns>Whether the run was known. A notification of an unknown run is discarded, but logging it is the caller's responsibility.</returns>
    /// <param name="end">How it ended. For a run disconnected without a signal, what happened after the last received tick is unknown.</param>
    /// <param name="unrecorded">Marks of the run at the time it ended (including marks added after the last tick; they do not arrive with tick updates).</param>
    public bool MarkTerminated(Guid runId, RunEnd? end = null, IReadOnlyList<UnrecordedObservation>? unrecorded = null)
    {
        var run = FindRun(runId);
        if (unrecorded is not null)
        {
            run?.ApplyUnrecorded(unrecorded);
        }

        run?.MarkTerminated(end);
        // The debuggee releases all waiters at shutdown (fail-open). The display follows it.
        run?.ClearHeld();

        return run is not null;
    }

    /// <summary>Matches a project with the reports already received for its build (idempotent by revision).</summary>
    private void ApplyKnownBindings(RunProjectState project)
    {
        if (_bindingsByBuild.TryGetValue(project.BuildId, out var byKind))
        {
            foreach (var report in byKind.Values)
            {
                project.ApplyBinding(report);
            }
        }
    }

    /// <summary>The last processed tick for this run (the copying side reads it to narrow the amount of statement scanning).</summary>
    public ulong FindLastProcessedTickSeq(Guid runId) => FindRun(runId)?.TickSeq ?? 0;

    /// <summary>Interval for rereading the usage. The value is the peak of the last 3 seconds, so reading every second does not miss a peak.</summary>
    public static readonly TimeSpan UsageReadInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Whether to read the usage at this tick (the copying side asks before reading). Read if <see cref="UsageReadInterval"/> has passed since the time of the tick last read.
    /// Also read for a run not read yet and a run whose time went back.
    /// </summary>
    public bool IsUsageDue(Guid runId, DateTimeOffset tickAt) =>
        FindRun(runId)?.UsageReadAt is not { } last || tickAt - last >= UsageReadInterval || tickAt < last;

    /// <summary>Copies the differences of Latest Recorded Values folded by Observation into the snapshot. Folding has one implementation, on the Observation side; this only places values.</summary>
    private static void ApplyLatestValueChanges(RunProjectState project, IReadOnlyList<LatestTraceValueChange> changes)
    {
        for (var i = 0; i < changes.Count; i++)
        {
            var change = changes[i];
            project.RecordLatestValue(change.StatementId, change.Value);
        }
    }

    /// <summary>Applies only what was updated in this tick. Anything without a hit since the previously processed tick is not touched.</summary>
    private static void ApplyActivity(RunProjectState project, ProjectActivitySnapshot activity, ulong previousTickSeq)
    {
        foreach (var file in activity.Files)
        {
            if (file.LastHitSeq <= previousTickSeq)
            {
                continue;
            }

            foreach (var statement in file.Statements)
            {
                if (statement.LastHitSeq > previousTickSeq)
                {
                    project.RecordStatementHit(statement.StatementId, statement.LastHitSeq);
                }
            }
        }
    }
}
