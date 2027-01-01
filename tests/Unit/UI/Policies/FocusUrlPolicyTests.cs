using RealtimeDebugger.Observation.Application.Statements;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.FocusLinks;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Policies;

/// <summary>
/// Locks in the UI side (pure functions) of the conversion between the Focus and the URL: resolving in the read source (in order from the outside, dropping inward from the component that cannot be resolved), and the UI reading a Focus Link made by the Control API back into the same Focus.
/// The form of the URL (format, parsing) belongs to <c>FocusLinkTests</c>, and "when it is evaluated and who writes" to <c>FocusUrlPolicyPaneTests</c>.
/// </summary>
public sealed class FocusUrlPolicyTests
{
    private const string RecordingId = "2026-09-09_120000";
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>When the UI reads and resolves the Focus Link that the Control API returns from a statement lookup, it becomes a live Focus with the file, method, and statement of that statement selected (round trip).</summary>
    [Fact]
    public void ControlApiFocusLink_ShouldResolveToTheStatement_InTheUi()
    {
        var source = new StubObservationState();
        var run = RunWithProject();
        source.Add(run);
        var map = run.FindProject(BuildId)!.InstrumentationMap;

        var url = StatementLookup.FocusLinkOf("http://localhost:5100/", RunId, BuildId, map, statementId: 1);

        Assert.NotNull(url);
        Assert.StartsWith("http://localhost:5100/?", url);
        Assert.Equal(
            new FocusSnapshot(null, RunId, BuildId, FileIndex: 0, MethodIndex: 1, StatementId: 1, TickSeq: null) { ProjectStableKey = "src/App", FileRelativePath = "A.cs" },
            Resolve(FocusLink.Parse(url), source));
    }

    /// <summary>
    /// Drops inward from the component that is not in the read source: everything if the run is absent, method / statement if the file of the relative path is not in the Map.
    /// If the build is absent (and there is no project with the same name), keeps the build and the relative path (waits) and drops the method and statement indexes (the tick stays because it belongs to the run).
    /// An opened place has the file index looked up by relative path and the name of the Map's project.
    /// </summary>
    [Fact]
    public void Resolve_ShouldDropUnresolvedComponents_AndEverythingInsideThem()
    {
        var source = new StubObservationState();
        source.Add(RunWithProject());
        var full = new FocusLink(RecordingId, RunId, BuildId, MethodIndex: 1, StatementId: 1, TickSeq: 10) { FileRelativePath = "A.cs" };
        var otherBuild = Guid.NewGuid();

        Assert.Equal(Opened(full), Resolve(full, source));
        Assert.Equal(new FocusSnapshot(RecordingId, null, null, null, null, null, null), Resolve(full with { RunId = Guid.NewGuid() }, source));
        Assert.Equal(new FocusSnapshot(RecordingId, RunId, otherBuild, null, null, null, 10) { FileRelativePath = "A.cs" }, Resolve(full with { BuildId = otherBuild }, source));
        Assert.Equal(
            new FocusSnapshot(RecordingId, RunId, BuildId, null, null, null, 10) { ProjectStableKey = "src/App" },
            Resolve(full with { FileRelativePath = "Gone.cs" }, source));
    }

    /// <summary>
    /// When the build is not in the read source and there is exactly one project with the same name, attaches to that build. The file is looked up by relative path, and method and statement are dropped
    /// (never silently attached to an index of another build). Says "the method could not be opened".
    /// </summary>
    [Fact]
    public void Resolve_ShouldBindToTheProjectOfTheSameName_WhenTheBuildIsGone()
    {
        var source = new StubObservationState();
        source.Add(RunWithProject(projectStableKey: "src/App"));
        var rebuilt = new FocusLink(null, RunId, Guid.NewGuid(), MethodIndex: 0, StatementId: 0, TickSeq: null)
        {
            ProjectStableKey = "src/App",
            FileRelativePath = "B.cs",
        };

        var resolved = Resolve(rebuilt, source);

        Assert.Equal(new FocusSnapshot(null, RunId, BuildId, FileIndex: 1, null, null, null) { ProjectStableKey = "src/App", FileRelativePath = "B.cs" }, resolved);
        Assert.Equal(FocusLinkPart.Method, FirstDropped(source, rebuilt, resolved));
    }

    /// <summary>
    /// When neither the build nor a project with the same name is in the read source, waits keeping the build and the names (when it arrives, the Focus Place Policy connects it). The indexes are dropped.
    /// The pane says that it is waiting, so the notice bar does not say the components of the place (it says the tick even while waiting).
    /// </summary>
    [Fact]
    public void Resolve_ShouldKeepTheBuildAndTheNames_WhenTheProjectIsNotThereYet()
    {
        var source = new StubObservationState();
        source.Add(RunWithProject(projectStableKey: "src/App"));
        var notYet = new FocusLink(null, RunId, Guid.NewGuid(), MethodIndex: 0, StatementId: 0, TickSeq: null)
        {
            ProjectStableKey = "src/Library",
            FileRelativePath = "L.cs",
        };

        var resolved = Resolve(notYet, source);

        Assert.Equal(new FocusSnapshot(null, RunId, notYet.BuildId, null, null, null, null) { ProjectStableKey = "src/Library", FileRelativePath = "L.cs" }, resolved);
        Assert.Null(FirstDropped(source, notYet, resolved));
    }

    /// <summary>
    /// The file is looked up by relative path. With the same build, the statement of that file stays too. A path not in the Map is "the file could not be opened".
    /// A URL without a relative path selects no file, and the statement is dropped with "the statement could not be opened" (the URL does not carry the Map's fileId).
    /// </summary>
    [Fact]
    public void Resolve_ShouldFindTheFileByPath_AndKeepTheStatementOfThatFile()
    {
        var source = new StubObservationState();
        source.Add(RunWithProject());
        var byPath = new FocusLink(null, RunId, BuildId, null, StatementId: 2, null) { FileRelativePath = "B.cs" };

        Assert.Equal(Opened(byPath), Resolve(byPath, source));
        Assert.Equal(FocusLinkPart.File, FirstDropped(source, byPath with { FileRelativePath = "Gone.cs" }, Resolve(byPath with { FileRelativePath = "Gone.cs" }, source)));

        var noPath = byPath with { FileRelativePath = null };
        Assert.Equal(new FocusSnapshot(null, RunId, BuildId, null, null, null, null) { ProjectStableKey = "src/App" }, Resolve(noPath, source));
        Assert.Equal(FocusLinkPart.Statement, FirstDropped(source, noPath, Resolve(noPath, source)));
    }

    /// <summary>A copy of the Focus also has the names of the place. The copy of the "place" that one-time notices compare against excludes the names (the place has not moved even if they are set later).</summary>
    [Fact]
    public void Of_ShouldCarryThePlaceNames_AndPlaceOfShouldDropThem()
    {
        var focus = new FocusState(Microsoft.Extensions.Logging.Abstractions.NullLogger<FocusState>.Instance);
        focus.SelectFile(RunId, BuildId, fileIndex: 1);
        focus.NamePlace("src/App", "B.cs");

        Assert.Equal(new FocusSnapshot(null, RunId, BuildId, 1, null, null, null) { ProjectStableKey = "src/App", FileRelativePath = "B.cs" }, FocusUrlPolicy.Of(focus));
        Assert.Equal(new FocusSnapshot(null, RunId, BuildId, 1, null, null, null), FocusUrlPolicy.PlaceOf(focus));
    }

    /// <summary>method and statement are siblings: even if one is out of the index, the other stays. A statement is dropped if it does not belong to the file.</summary>
    [Fact]
    public void Resolve_ShouldKeepMethodAndStatementIndependently()
    {
        var source = new StubObservationState();
        source.Add(RunWithProject());
        var link = new FocusLink(null, RunId, BuildId, MethodIndex: 5, StatementId: 1, TickSeq: null) { FileRelativePath = "A.cs" };

        Assert.Equal(Opened(link) with { MethodIndex = null }, Resolve(link, source));
        // Statement 2 belongs to file 1. It is dropped in file 0.
        Assert.Equal(Opened(link) with { MethodIndex = null, StatementId = null }, Resolve(link with { StatementId = 2 }, source));
    }

    /// <summary>
    /// The tick is a component regardless of the read source. In LIVE, keeps only a tick whose snapshot can be made (the run is running and it is in the window. The Seek Policy fits one later than the latest),
    /// and drops a tick whose snapshot cannot be made (outside the window, the run has ended) and says "the tick could not be opened".
    /// </summary>
    [Fact]
    public void Resolve_ShouldKeepTick_WhenLive_OnlyWhileItsSnapshotCanBeBuilt()
    {
        var source = new StubObservationState();
        var run = RunWithProject();
        source.Add(run);
        var recorder = new ProjectFlightRecorder(3, new FlightRecorderRetention(RingTicks: 16, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));
        for (var tick = 1UL; tick <= 40; tick++)
        {
            recorder.Record([1], tick, DateTimeOffset.UnixEpoch.AddSeconds(tick));
        }

        source.ActivityTickHistorySource = (_, _, from, to) => recorder.CaptureActivityTickHistory(from, to);
        var link = new FocusLink(null, RunId, BuildId, MethodIndex: null, StatementId: null, TickSeq: 30) { FileRelativePath = "B.cs" };

        Assert.Equal(Opened(link), Resolve(link, source));
        Assert.Equal(Opened(link) with { TickSeq = 99 }, Resolve(link with { TickSeq = 99 }, source));

        var passed = Resolve(link with { TickSeq = 4 }, source);
        Assert.Equal(Opened(link) with { TickSeq = null }, passed);
        Assert.Equal(FocusLinkPart.Tick, FirstDropped(source,link with { TickSeq = 4 }, passed));

        run.MarkTerminated();
        Assert.Equal(Opened(link) with { TickSeq = null }, Resolve(link, source));
    }

    /// <summary>A copy of the Focus: the tick is written only when pinned (regardless of the read source). Not written at the latest.</summary>
    [Fact]
    public void Of_ShouldWriteTick_OnlyWhilePinned_InAnyMode()
    {
        var focus = new FocusState(Microsoft.Extensions.Logging.Abstractions.NullLogger<FocusState>.Instance);
        focus.SelectFile(RunId, BuildId, fileIndex: 1);
        Assert.Equal(new FocusSnapshot(null, RunId, BuildId, 1, null, null, null), FocusUrlPolicy.Of(focus));

        focus.SeekTo(30);
        Assert.Equal(new FocusSnapshot(null, RunId, BuildId, 1, null, null, 30), FocusUrlPolicy.Of(focus));

        focus.EnterRecording(RecordingId, RunId, BuildId, 1, null, null, tickSeq: null);
        Assert.Equal(new FocusSnapshot(RecordingId, RunId, BuildId, 1, null, null, null), FocusUrlPolicy.Of(focus));

        focus.SeekTo(120);
        Assert.Equal(new FocusSnapshot(RecordingId, RunId, BuildId, 1, null, null, 120), FocusUrlPolicy.Of(focus));
    }

    /// <summary><c>set</c> in the URL is not a component of the Focus (the configuration holds the current set). Reading it does not change the resolved Focus, and it is not counted as a dropped component (no notice bar is shown).</summary>
    [Fact]
    public void Resolve_ShouldIgnoreASetInTheUrl()
    {
        var source = new StubObservationState();
        source.Add(RunWithProject());
        var link = FocusLink.Parse($"http://localhost:5100/?run={RunId}&build={BuildId}&path=A.cs&set=gone");

        var resolved = Resolve(link, source);

        Assert.Equal(Opened(link), resolved);
        Assert.Null(FirstDropped(source, link, resolved));
    }

    /// <summary>Says the outermost of the dropped components (the inner ones drop along with it). If both method and statement dropped, method. Null if nothing dropped.</summary>
    [Fact]
    public void FirstDropped_ShouldNameTheOutermostDroppedComponent()
    {
        var source = new StubObservationState();
        source.Add(RunWithProject());

        FocusLinkPart? Dropped(FocusLink link) => FirstDropped(source,link, Resolve(link, source));

        Assert.Null(Dropped(new FocusLink(null, RunId, BuildId, 1, 1, null) { FileRelativePath = "A.cs" }));
        Assert.Equal(FocusLinkPart.Run, Dropped(new FocusLink(null, Guid.NewGuid(), BuildId, null, null, null) { FileRelativePath = "A.cs" }));
        Assert.Null(Dropped(new FocusLink(null, RunId, Guid.NewGuid(), 0, 0, null) { FileRelativePath = "A.cs" }));
        Assert.Equal(FocusLinkPart.File, Dropped(new FocusLink(null, RunId, BuildId, 0, null, null) { FileRelativePath = "Gone.cs" }));
        Assert.Equal(FocusLinkPart.Method, Dropped(new FocusLink(null, RunId, BuildId, 9, 9, null) { FileRelativePath = "A.cs" }));
        Assert.Equal(FocusLinkPart.Statement, Dropped(new FocusLink(null, RunId, BuildId, 0, 2, null) { FileRelativePath = "A.cs" }));
    }

    /// <summary>
    /// The hit of the Focus is kept only when the tick and the statement are resolved and that tick has a hit of that statement with that number. If there is no hit with that number or it is a hit of another statement, drops only the hit and says "the hit could not be opened".
    /// If the statement drops, the hit drops along with it, and the statement is what is said.
    /// </summary>
    [Fact]
    public void Resolve_ShouldKeepTheHit_OnlyWhenTheStatementHasTheHitOfThatSeq()
    {
        var source = SourceWithNodes();
        var link = new FocusLink(RecordingId, RunId, BuildId, MethodIndex: null, StatementId: 1, TickSeq: 10) { FileRelativePath = "A.cs", HitSeq = TraceEventNumbering.SeqOf(10, 1) };

        Assert.Equal(Opened(link), Resolve(link, source));
        Assert.Null(FirstDropped(source,link, Resolve(link, source)));

        foreach (var missing in new[] { link with { HitSeq = TraceEventNumbering.SeqOf(10, 0) }, link with { HitSeq = TraceEventNumbering.SeqOf(10, 2) }, link with { TickSeq = 11 } })
        {
            var resolved = Resolve(missing, source);
            Assert.Equal(Opened(missing) with { HitSeq = null }, resolved);
            Assert.Equal(FocusLinkPart.Hit, FirstDropped(source,missing, resolved));
        }

        var noStatement = link with { StatementId = 2 };
        Assert.Null(Resolve(noStatement, source).HitSeq);
        Assert.Equal(FocusLinkPart.Statement, FirstDropped(source,noStatement, Resolve(noStatement, source)));
    }

    /// <summary>
    /// The node of the Focus is kept only when the place matches the code of the node (the method for a method node, the head statement for an iteration node) and the window has a trace event under it.
    /// If it does not match, there is no trace event, or it is not in the table, drops only the node and says "the node could not be opened". If the place drops, the place is what is said.
    /// </summary>
    [Fact]
    public void Resolve_ShouldKeepTheNode_OnlyWhenThePlaceIsItsCode_AndItHasEventsInTheWindow()
    {
        var source = SourceWithNodes();
        var methodNode = new FocusLink(RecordingId, RunId, BuildId, MethodIndex: 0, StatementId: null, TickSeq: null) { FileRelativePath = "A.cs", ExecutionNodeId = 1 };
        var iterationNode = new FocusLink(RecordingId, RunId, BuildId, MethodIndex: null, StatementId: 1, TickSeq: 10) { FileRelativePath = "A.cs", ExecutionNodeId = 2 };

        Assert.Equal(Opened(methodNode), Resolve(methodNode, source));
        Assert.Equal(Opened(iterationNode), Resolve(iterationNode, source));
        Assert.Null(FirstDropped(source,iterationNode, Resolve(iterationNode, source)));

        // The place does not match the code (node 1 is method 0), no trace event under it in the window (node 3), not in the table (node 99).
        foreach (var missing in new[] { methodNode with { MethodIndex = 1 }, methodNode with { ExecutionNodeId = 3, FileRelativePath = "B.cs" }, methodNode with { ExecutionNodeId = 99 } })
        {
            var resolved = Resolve(missing, source);
            Assert.Equal(Opened(missing) with { ExecutionNodeId = null }, resolved);
            Assert.Equal(FocusLinkPart.Node, FirstDropped(source,missing, resolved));
        }

        var noFile = methodNode with { FileRelativePath = "Gone.cs" };
        Assert.Null(Resolve(noFile, source).ExecutionNodeId);
        Assert.Equal(FocusLinkPart.File, FirstDropped(source,noFile, Resolve(noFile, source)));
    }

    /// <summary>A copy of the Focus has the node and the hit. The copy of the "place" that one-time notices compare against excludes the position in time (tick and hit) and keeps the node.</summary>
    [Fact]
    public void Of_ShouldCarryTheNodeAndTheHit_AndPlaceOfShouldDropTheTickAndTheHit()
    {
        var focus = new FocusState(Microsoft.Extensions.Logging.Abstractions.NullLogger<FocusState>.Instance);
        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 1, tickSeq: 10, hitSeq: 1);

        Assert.Equal(new FocusSnapshot(null, RunId, BuildId, 0, null, 1, 10) { HitSeq = 1UL }, FocusUrlPolicy.Of(focus));
        Assert.Equal(new FocusSnapshot(null, RunId, BuildId, 0, null, 1, null), FocusUrlPolicy.PlaceOf(focus));

        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: 1, nodeId: 2);
        Assert.Equal(new FocusSnapshot(null, RunId, BuildId, 0, null, 1, 10) { ExecutionNodeId = 2 }, FocusUrlPolicy.Of(focus));
        Assert.Equal(new FocusSnapshot(null, RunId, BuildId, 0, null, 1, null) { ExecutionNodeId = 2 }, FocusUrlPolicy.PlaceOf(focus));
    }

    private static FocusSnapshot Resolve(FocusLink link, IObservationRuns source) => FocusUrlPolicy.Resolve(link, source);

    /// <summary>The place the URL says (the file is a relative path) as opened in <see cref="RunWithProject"/>: with the file index looked up by relative path and the name of the Map's project.</summary>
    private static FocusSnapshot Opened(FocusLink link) =>
        new(link.RecordingId, link.RunId, link.BuildId, link.FileRelativePath == "A.cs" ? 0 : 1, link.MethodIndex, link.StatementId, link.TickSeq)
        {
            ProjectStableKey = InstrumentationMapFactory.DefaultProjectStableKey,
            FileRelativePath = link.FileRelativePath,
            ExecutionNodeId = link.ExecutionNodeId,
            HitSeq = link.HitSeq,
        };

    private static FocusLinkPart? FirstDropped(IObservationRuns source, FocusLink link, FocusSnapshot resolved) => FocusUrlPolicy.FirstDropped(link, resolved, source);

    /// <summary>
    /// Adds a node table and a window to <see cref="RunWithProject"/> (tick 100). Nodes: 1 = method (statement 0 = method 0 of file 0), 2 = iteration under 1 (head statement 1), 3 = method (statement 2 = file 1).
    /// Window: hits of statement 0 (node 1) and statement 1 (node 2) at tick 10. Node 3 has no trace events.
    /// </summary>
    private static StubObservationState SourceWithNodes()
    {
        var run = RunWithProject();
        run.AdvanceTick(100, DateTimeOffset.UnixEpoch);
        var record = new TraceTickRecord(
            10,
            DateTimeOffset.UnixEpoch,
            TraceEventNumbering.Numbered(10, [new TraceHitEntry(BuildId, 0, 1, DateTimeOffset.UnixEpoch, [], 1), new TraceHitEntry(BuildId, 1, 1, DateTimeOffset.UnixEpoch, [], 2)]),
            []);
        var source = new StubObservationState
        {
            ExecutionNodes = ExecutionNodeTable.Restore([new(BuildId, 1, 0, 0, 1), new(BuildId, 2, 1, 1, 1, 1), new(BuildId, 3, 0, 2, 1)]),
            TraceTickHistorySource = (_, _, from, to) =>
                new TraceTickHistory(from, to, [.. new[] { record }.Where(r => r.TickSeq >= from && r.TickSeq <= to)], retainedFromTickSeq: 0, latestObservedTickSeq: to),
        };
        source.Add(run);
        return source;
    }

    /// <summary>A run with 2 methods in file 0 (statements 0 and 1) and 1 method in file 1 (statement 2).</summary>
    private static RunState RunWithProject(string projectStableKey = InstrumentationMapFactory.DefaultProjectStableKey)
    {
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectStableKey: projectStableKey,
            files:
            [
                InstrumentationMapFactory.File("A.cs", methods: [InstrumentationMapFactory.Method("M0", 0), InstrumentationMapFactory.Method("M1", 1)]),
                InstrumentationMapFactory.File("B.cs", methods: [InstrumentationMapFactory.Method("N0", 2)]),
            ],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 2),
                InstrumentationMapFactory.Statement(fileId: 1, methodId: 0),
            ]);
        var run = new RunState(RunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        return run;
    }
}
