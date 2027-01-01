using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Unit.UI.Support.ObservationRunStoreInputs;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>
/// The update rules of observed facts (last hit, held, last wait, Latest Recorded Value) by ticks, registrations, and terminations. Locks them in by building by hand arrival orders and boundary ticks that are hard to produce by running.
/// For facts of configuration (binding reports, compile feedback), see <see cref="ObservationRunStoreObservationConfigurationStatusTests"/>.
/// </summary>
public sealed class ObservationRunStoreTests
{
    private static readonly Guid OtherBuildId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    /// <summary>
    /// A tick carries "all current hits" every time, so hits at or before the last processed tick are sent again every tick.
    /// Taking them in would make a cooled statement look as if it warmed up again with every old tick.
    /// </summary>
    [Fact]
    public void ApplyTick_ShouldIgnoreHits_NotNewerThanLastProcessedTick()
    {
        var store = new ObservationRunStore();
        store.ApplyTick(TickAt(tickSeq: 100, FileHit(fileIndex: 0, lastHitSeq: 100, StatementHit(0, 100))), RootPath);

        // Tick 101. The hit of file 0 stays at 100 (it did not run in this tick).
        store.ApplyTick(TickAt(tickSeq: 101, FileHit(fileIndex: 0, lastHitSeq: 100, StatementHit(0, 55))), RootPath);

        Assert.Equal(100UL, Project(store).LastHitSeqOfStatement(0));
    }

    /// <summary>The age (= current tick - last hit tick) comes out as the result of advancing the tick after recording the hits.</summary>
    [Fact]
    public void ApplyTick_ShouldRecordHits_BeforeAdvancingTick()
    {
        var store = new ObservationRunStore();

        store.ApplyTick(TickAt(tickSeq: 100, FileHit(fileIndex: 0, lastHitSeq: 100, StatementHit(0, 100))), RootPath);

        Assert.Equal(100UL, store.FindRun(RunId)!.TickSeq);
        Assert.Equal(100UL, Project(store).LastHitSeqOfStatement(0));
    }

    [Fact]
    public void ApplyTick_ShouldKeepStatementHit_WhenNewerThanLastProcessedTick()
    {
        var store = new ObservationRunStore();
        store.ApplyTick(TickAt(tickSeq: 100, FileHit(fileIndex: 0, lastHitSeq: 100, StatementHit(0, 100))), RootPath);

        store.ApplyTick(TickAt(tickSeq: 101, FileHit(fileIndex: 0, lastHitSeq: 101, StatementHit(0, 101))), RootPath);

        Assert.Equal(101UL, store.FindRun(RunId)!.TickSeq);
        Assert.Equal(101UL, Project(store).LastHitSeqOfStatement(0));
    }

    /// <summary>
    /// There is one tick per run (process). The debuggee puts the activity of all projects in every flush, so
    /// even when one tick has several projects there is one tick number, and the last hits of all projects are updated with that tick.
    /// </summary>
    [Fact]
    public void ApplyTick_ShouldAdvanceOneTickForTheRun_AcrossAllProjects()
    {
        var store = new ObservationRunStore();

        store.ApplyTick(
            TickAt(
                tickSeq: 100,
                Activity(BuildId, FileHit(fileIndex: 0, lastHitSeq: 100, StatementHit(0, 100))),
                Activity(OtherBuildId, FileHit(fileIndex: 0, lastHitSeq: 100, StatementHit(0, 100)))),
            RootPath);

        var run = store.FindRun(RunId)!;
        Assert.Equal(100UL, run.TickSeq);
        Assert.Equal(100UL, run.FindProject(BuildId)!.LastHitSeqOfStatement(0));
        Assert.Equal(100UL, run.FindProject(OtherBuildId)!.LastHitSeqOfStatement(0));
    }

    /// <summary>Ids inconsistent with the Map (outside the array range) are not recorded. A broken tick must not throw an exception and stop the store.</summary>
    [Fact]
    public void ApplyTick_ShouldIgnoreIds_OutsideInstrumentationMap()
    {
        var store = new ObservationRunStore();

        store.ApplyTick(TickAt(tickSeq: 100, FileHit(fileIndex: 7, lastHitSeq: 100, StatementHit(99, 100))), RootPath);

        var project = Project(store);
        Assert.Equal(0UL, project.LastHitSeqOfStatement(99));
    }

    /// <summary>The "what changed" in a notification names the run (so that panes that look only at the run of the Focus can skip it).</summary>
    [Fact]
    public void ApplyTick_ShouldReportTickChange_NamingTheRun()
    {
        var store = new ObservationRunStore();

        var change = store.ApplyTick(TickAt(tickSeq: 100, FileHit(fileIndex: 0, lastHitSeq: 100)), RootPath);

        Assert.Equal(new ObservationChange(ObservationChangeKind.Tick, RunId), change);
    }

    [Fact]
    public void ApplyRegistration_ShouldReportRegisteredChange_NamingTheRun()
    {
        var store = new ObservationRunStore();

        var change = store.ApplyRegistration(Registration());

        Assert.Equal(new ObservationChange(ObservationChangeKind.RunRegistered, RunId), change);
    }

    [Fact]
    public void MarkTerminated_ShouldClearIsRunning_ForNamedRun()
    {
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration());

        store.MarkTerminated(RunId);

        Assert.False(store.FindRun(RunId)!.IsRunning);
    }

    /// <summary>
    /// For a run disconnected without a signal, what came after the last received tick is unknown (the record is not complete). The marks as of the end (losses found by the end signal) also arrive with the termination notification.
    /// How it ended is a current state, so it disappears when the same run reconnects.
    /// </summary>
    [Fact]
    public void MarkTerminated_ShouldKeepTheEndAndMarks_UntilTheSameRunReconnects()
    {
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration());
        UnrecordedObservation[] marks = [new(UnrecordedObservationReason.TicksNotReceived, null, null, 6)];

        store.MarkTerminated(RunId, new RunEnd(RunEndKind.Disconnected, 5), marks);

        var run = store.FindRun(RunId)!;
        Assert.Equal(new RunEnd(RunEndKind.Disconnected, 5), run.End);
        Assert.Equal(marks, run.Unrecorded);
        Assert.True(run.IsRecordIncomplete);

        store.ApplyRegistration(Registration());

        Assert.Null(run.End);
        Assert.True(run.IsRunning);
    }

    /// <summary>
    /// A pid is unique only within a machine and is also reused. Locks in that a run on another machine with the same pid
    /// is not treated as terminated along with it.
    /// </summary>
    [Fact]
    public void MarkTerminated_ShouldNotAffectOtherRun_SharingTheSameProcessId()
    {
        var otherRunId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration());
        store.ApplyRegistration(Registration(runId: otherRunId));

        store.MarkTerminated(RunId);

        Assert.False(store.FindRun(RunId)!.IsRunning);
        Assert.True(store.FindRun(otherRunId)!.IsRunning);
    }

    /// <summary>
    /// A tick does not carry descriptive metadata, so if it arrives before the registration, a run with an empty display name is made.
    /// Unless the registration that arrives later corrects it, the run stays nameless until the debugger is restarted.
    /// </summary>
    [Fact]
    public void ApplyRegistration_ShouldFillMetadata_OfRunCreatedByEarlierTick()
    {
        var store = new ObservationRunStore();
        store.ApplyTick(TickAt(tickSeq: 100, FileHit(fileIndex: 0, lastHitSeq: 100)), RootPath);

        Assert.Equal(string.Empty, store.FindRun(RunId)!.DisplayName);

        store.ApplyRegistration(Registration(entryAssemblyName: "App"));

        var run = store.FindRun(RunId)!;
        Assert.Equal("App", run.DisplayName);
        Assert.Equal("DEV-01", run.MachineName);
    }

    /// <summary>
    /// The registration is also the only origin of the source locations (the root on the current disk, the storage location of the snapshot). For a project made by a tick that arrived first,
    /// the locations are provisional (empty), so they are filled in when the registration arrives. Otherwise Code would be left without a place to read.
    /// </summary>
    [Fact]
    public void ApplyRegistration_ShouldFillSource_OfProjectCreatedByEarlierTick()
    {
        var store = new ObservationRunStore();
        store.ApplyTick(TickAt(tickSeq: 100, FileHit(fileIndex: 0, lastHitSeq: 100)), _ => ProjectSourceSnapshot.Unknown);

        Assert.Equal(string.Empty, Project(store).ProjectRootPath);
        Assert.Null(Project(store).BuildSnapshotDirectory);

        store.ApplyRegistration(Registration(buildSnapshotDirectory: @"C:\repo\.rtd\session\builds\b1"));

        Assert.Equal(@"C:\repo\src\App", Project(store).ProjectRootPath);
        Assert.Equal(@"C:\repo\.rtd\session\builds\b1", Project(store).BuildSnapshotDirectory);
    }

    /// <summary>
    /// By the run contract, a reconnection after a momentary disconnection is notified again with the same RunId. Terminated → restored can happen as a fact, so
    /// the terminated display must not stay after the restoration (separate from the rule of not removing ended runs).
    /// </summary>
    [Fact]
    public void ApplyRegistration_ShouldRestoreIsRunning_AfterReconnect()
    {
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration());
        store.MarkTerminated(RunId);

        store.ApplyRegistration(Registration());

        Assert.True(store.FindRun(RunId)!.IsRunning);
    }

    /// <summary>Held is a copy of the current value folded by Observation. The dictionary carried by the tick can be read as is (the folding rules belong to <c>ProjectTraceStateTests</c>).</summary>
    [Fact]
    public void ApplyTick_ShouldMirrorHeld_FromObservation()
    {
        var store = new ObservationRunStore();

        store.ApplyTick(TickAt(tickSeq: 100, Held(HeldStatementOf(statementId: 0, 7, 9))), RootPath);

        var held = Assert.Single(Project(store).Held.Values);
        Assert.Equal([7, 9], held.Threads.Select(thread => thread.ThreadId));
        Assert.Equal(DateTimeOffset.UnixEpoch.AddMilliseconds(100), held.Since);

        // A tick in which all threads were released carries an empty current value.
        store.ApplyTick(TickAt(tickSeq: 101, Held()), RootPath);
        Assert.Empty(Project(store).Held);
    }

    /// <summary>As long as Observation returns the same dictionary, the copy keeps the same reference too (no allocation on steady ticks).</summary>
    [Fact]
    public void ApplyTick_ShouldKeepHeldDictionaryInstance_WhenObservationReturnsTheSameHeld()
    {
        var store = new ObservationRunStore();
        var activity = Held(HeldStatementOf(statementId: 0, 7));
        store.ApplyTick(TickAt(tickSeq: 100, activity), RootPath);
        var before = Project(store).Held;

        store.ApplyTick(TickAt(tickSeq: 101, activity), RootPath);

        Assert.Same(before, Project(store).Held);
    }

    /// <summary>Held copies finite and infinite waits as is, without distinguishing them.</summary>
    [Fact]
    public void ApplyTick_ShouldMirrorFiniteAndIndefiniteHeldThreads()
    {
        var store = new ObservationRunStore();
        var at = DateTimeOffset.UnixEpoch;
        HeldStatement mixed = new(0, [new HeldThread(7, 0, at, LimitMs: 250, StartSeq: 1), new HeldThread(9, 0, at.AddMilliseconds(5), LimitMs: null, StartSeq: 2)], at);
        HeldStatement finiteOnly = new(1, [new HeldThread(8, 0, at, LimitMs: 250, StartSeq: 3)], at);

        store.ApplyTick(TickAt(tickSeq: 100, Held(mixed, finiteOnly)), RootPath);

        var held = Project(store).Held;
        Assert.Equal([7, 9], held[0].Threads.Select(thread => thread.ThreadId));
        Assert.Equal((8, 250), (Assert.Single(held[1].Threads).ThreadId, held[1].Threads[0].LimitMs));
    }

    /// <summary>The last wait is a copy like held. Unlike held, it does not disappear on termination (like the last hit, "the fact that happened last").</summary>
    [Fact]
    public void ApplyTick_ShouldMirrorWaited_FromObservation_AndKeepItAfterTermination()
    {
        var store = new ObservationRunStore();
        var activity = Waited(new WaitedStatement(StatementId: 1, TickSeq: 100, ThreadId: 7, WaitMs: 250, DateTimeOffset.UnixEpoch));

        store.ApplyTick(TickAt(tickSeq: 100, activity), RootPath);
        var before = Project(store).Waited;
        store.ApplyTick(TickAt(tickSeq: 101, activity), RootPath);
        store.MarkTerminated(RunId);

        Assert.Same(before, Project(store).Waited);
        Assert.Equal((100ul, 7, 250), (before[1].TickSeq, before[1].ThreadId, before[1].WaitMs));
    }

    /// <summary>The debuggee releases all waiters on shutdown (fail-open). No held is left on an ended run.</summary>
    [Fact]
    public void MarkTerminated_ShouldClearHeld()
    {
        var store = new ObservationRunStore();
        store.ApplyTick(TickAt(tickSeq: 100, Held(HeldStatementOf(statementId: 0, 7))), RootPath);

        store.MarkTerminated(RunId);

        Assert.Empty(Project(store).Held);
    }

    /// <summary>
    /// The release on disconnection (Release) is best-effort and may not arrive. If the held copy stayed on reconnection (re-registration of the same RunId),
    /// it would look held although it is running, so re-registration empties the copy and starts over from the current value the next tick carries.
    /// </summary>
    [Fact]
    public void ApplyRegistration_ShouldClearHeld_OnReconnect()
    {
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration());
        store.ApplyTick(TickAt(tickSeq: 100, Held(HeldStatementOf(statementId: 0, 7))), RootPath);

        store.ApplyRegistration(Registration());

        Assert.Empty(Project(store).Held);
    }

    /// <summary>The marks of a run (observations that could not be put in the record) are copied as is from the list that arrived with the tick. They are facts that do not disappear, so the list of a later tick contains the earlier list.</summary>
    [Fact]
    public void ApplyTick_ShouldCopyRunUnrecorded()
    {
        var store = new ObservationRunStore();
        UnrecordedObservation[] unrecorded = [new(UnrecordedObservationReason.ProjectNotRegistered, Guid.NewGuid(), null, 100)];

        store.ApplyTick(TickAt(tickSeq: 100, Activity(BuildId)) with { Unrecorded = unrecorded }, RootPath);

        Assert.Same(unrecorded, Assert.Single(store.Runs).Unrecorded);
    }

    /// <summary>Source Loss is a running total per run. Added up across ticks.</summary>
    [Fact]
    public void ApplyTick_ShouldAccumulateLoss()
    {
        var store = new ObservationRunStore();

        store.ApplyTick(TickAt(tickSeq: 100, Activity(BuildId, sourceLossCount: 3)), RootPath);
        store.ApplyTick(TickAt(tickSeq: 101, Activity(BuildId, sourceLossCount: 4)), RootPath);

        Assert.Equal(7, Project(store).LossCount);
    }

    /// <summary>The Latest Recorded Value is a copy of the changes folded by Observation. Values are not rebuilt; the reference is placed as is (the folding rules belong to <c>ProjectTraceStateTests</c>).</summary>
    [Fact]
    public void ApplyTick_ShouldMirrorLatestValueChanges_WithoutRebuildingValues()
    {
        var store = new ObservationRunStore();
        var change = Change(statementId: 0, summary: "2", threadId: 9);

        store.ApplyTick(TickAt(tickSeq: 100, Changes(change)), RootPath);

        Assert.Same(change.Value, Project(store).LatestRecordedValueOf(0));
    }

    /// <summary>The Latest Recorded Value is per statement. Not overwritten by the change of another statement in the same tick.</summary>
    [Fact]
    public void ApplyTick_ShouldKeepLatestValue_PerStatement()
    {
        var store = new ObservationRunStore();

        store.ApplyTick(TickAt(tickSeq: 100, Changes(Change(0, "c"), Change(1, "b"))), RootPath);

        Assert.Equal("c", SummaryOf(Project(store).LatestRecordedValueOf(0)));
        Assert.Equal("b", SummaryOf(Project(store).LatestRecordedValueOf(1)));
    }

    /// <summary>The Latest Recorded Value stays even after the Tracepoint is removed (ticks without hits). An untouched snapshot keeps its reference too (no allocation on steady ticks).</summary>
    [Fact]
    public void ApplyTick_ShouldKeepLatestValueInstance_WhenLaterTickCarriesNoHit()
    {
        var store = new ObservationRunStore();
        store.ApplyTick(TickAt(tickSeq: 100, Changes(Change(0, "a"))), RootPath);
        var before = Project(store).LatestRecordedValueOf(0);

        store.ApplyTick(TickAt(tickSeq: 101, FileHit(fileIndex: 0, lastHitSeq: 101, StatementHit(0, 101))), RootPath);

        Assert.Same(before, Project(store).LatestRecordedValueOf(0));
    }

    /// <summary>Layer 2 does not move Layer 1. The last hit tick does not advance on a tick with only changes (the activity carries the tick; the two layers are copied independently).</summary>
    [Fact]
    public void ApplyTick_ShouldNotAdvanceLastHit_FromLatestValueChanges()
    {
        var store = new ObservationRunStore();

        store.ApplyTick(TickAt(tickSeq: 100, Changes(Change(0, "a"))), RootPath);

        Assert.Equal(0UL, Project(store).LastHitSeqOfStatement(0));
    }

    /// <summary>
    /// The hits of a tick that arrived before the registration (provisional run) are not lost after the registration. TraceHit is transient data that cannot be recovered from accumulation, and
    /// is the very reason for keeping the provisional run.
    /// </summary>
    [Fact]
    public void ApplyRegistration_ShouldKeepLatestValue_OfRunCreatedByEarlierTick()
    {
        var store = new ObservationRunStore();
        store.ApplyTick(TickAt(tickSeq: 100, Changes(Change(0, "a"))), _ => ProjectSourceSnapshot.Unknown);

        store.ApplyRegistration(Registration());

        Assert.Equal("a", SummaryOf(Project(store).LatestRecordedValueOf(0)));
        Assert.Equal(@"C:\repo\src\App", Project(store).ProjectRootPath);
    }

    /// <summary>The end of a run is a fact, not a reason to delete observation results. The Latest Recorded Value stays too.</summary>
    [Fact]
    public void MarkTerminated_ShouldKeepLatestValue()
    {
        var store = new ObservationRunStore();
        store.ApplyTick(TickAt(tickSeq: 100, Changes(Change(0, "a"))), RootPath);

        store.MarkTerminated(RunId);

        Assert.Equal("a", SummaryOf(Project(store).LatestRecordedValueOf(0)));
    }

    /// <summary>Changes with a statement id inconsistent with the Map are not copied (a broken tick must not throw an exception and stop the store).</summary>
    [Fact]
    public void ApplyTick_ShouldIgnoreLatestValueChanges_OutsideInstrumentationMap()
    {
        var store = new ObservationRunStore();

        store.ApplyTick(TickAt(tickSeq: 100, Changes(Change(99, "a"))), RootPath);

        Assert.Null(Project(store).LatestRecordedValueOf(99));
    }

    private static RunProjectState Project(ObservationRunStore store) => store.FindRun(RunId)!.FindProject(BuildId)!;

    private static readonly IReadOnlyDictionary<int, HeldStatement> NoHeld = new Dictionary<int, HeldStatement>();
    private static readonly IReadOnlyDictionary<int, WaitedStatement> NoWaited = new Dictionary<int, WaitedStatement>();

    /// <summary>The current value of held folded by Observation (the store only copies it).</summary>
    private static ProjectActivitySnapshot Held(params HeldStatement[] held) =>
        new(
            BuildId, ProjectName: "App", InstrumentationMap: Map(BuildId), Files: [],
            LatestTraceValueChanges: [], Held: held.ToDictionary(entry => entry.StatementId), Waited: NoWaited, LossCount: 0);

    private static HeldStatement HeldStatementOf(int statementId, params int[] threadIds) =>
        new(statementId, [.. threadIds.Select(thread => new HeldThread(thread, 0, DateTimeOffset.UnixEpoch, LimitMs: null, StartSeq: 1))], DateTimeOffset.UnixEpoch.AddMilliseconds(100));

    /// <summary>The current value of the last wait folded by Observation (the store only copies it).</summary>
    private static ProjectActivitySnapshot Waited(params WaitedStatement[] waited) =>
        new(
            BuildId, ProjectName: "App", InstrumentationMap: Map(BuildId), Files: [],
            LatestTraceValueChanges: [], Held: NoHeld, Waited: waited.ToDictionary(entry => entry.StatementId), LossCount: 0);

    private static ProjectActivitySnapshot Activity(Guid buildId, long sourceLossCount) =>
        new(buildId, ProjectName: "App", InstrumentationMap: Map(buildId), Files: [], LatestTraceValueChanges: [], Held: NoHeld, Waited: NoWaited, LossCount: sourceLossCount);

    /// <summary>The changes of the Latest Recorded Value folded by Observation (the store only copies them).</summary>
    private static ProjectActivitySnapshot Changes(params LatestTraceValueChange[] changes) =>
        new(BuildId, ProjectName: "App", InstrumentationMap: Map(BuildId), Files: [], LatestTraceValueChanges: changes, Held: NoHeld, Waited: NoWaited, LossCount: 0);

    private static LatestTraceValueChange Change(int statementId, string summary, int threadId = 1, ulong tickSeq = 100) =>
        new(statementId, new RecordedTraceValue(tickSeq, Hit(statementId, summary, threadId)));

    /// <summary>A hit with one variable (only the summary differs). The Observation side has already separated the projects, so one BuildId is enough.</summary>
    private static TraceHitEntry Hit(int statementId, string summary, int threadId = 1, int hitAtMs = 0) =>
        new(BuildId, statementId, threadId, DateTimeOffset.UnixEpoch.AddMilliseconds(hitAtMs), [new VariableNode("x", "System.Int32", summary, VariableKind.Primitive, [])]);

    private static string? SummaryOf(RecordedTraceValue? value) => value?.Hit.Locals[0].Summary;

    private static ProjectSourceSnapshot RootPath(Guid buildId) => new(@"C:\repo\src\App", null, []);

    private static StatementHitSnapshot StatementHit(int statementId, ulong lastHitSeq) =>
        new(statementId, lastHitSeq);

    private static FileActivitySnapshot FileHit(int fileIndex, ulong lastHitSeq, params StatementHitSnapshot[] statements) =>
        new(fileIndex, lastHitSeq, statements);

    private static ProjectActivitySnapshot Activity(Guid buildId, params FileActivitySnapshot[] files) =>
        new(buildId, ProjectName: "App", InstrumentationMap: Map(buildId), Files: files, LatestTraceValueChanges: [], Held: NoHeld, Waited: NoWaited, LossCount: 0);

    private static ObservationTickSnapshot TickAt(ulong tickSeq, params FileActivitySnapshot[] files) =>
        TickAt(tickSeq, Activity(BuildId, files));

    private static ObservationTickSnapshot TickAt(ulong tickSeq, params ProjectActivitySnapshot[] projects) =>
        new(
            RunId,
            ProcessId: 4242,
            RunStartedAt: DateTimeOffset.UnixEpoch,
            TickSeq: tickSeq,
            Timestamp: DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq),
            Projects: projects,
            Unrecorded: []);
}
