using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.Tests.Unit.UI.Scope;

/// <summary>The project › file skeleton of the run of the Focus (expansion state), the heat of rows (heat rollup), and the rules of the run rows of the heading.</summary>
public sealed class ScopeTreeProjectionTests
{
    private static readonly IReadOnlySet<ScopeNodeKey> AllExpanded = new HashSet<ScopeNodeKey>();
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch;

    /// <summary>The empty state before any connection. Made by hand because "the moment when nothing is connected yet" is hard to catch on the real thing. Also empty when the Focus has no run or its run is not in the read source.</summary>
    [Fact]
    public void BuildStructure_ShouldReturnEmpty_WhenNoRunIsConnectedOrFocused()
    {
        var run = new UiProjectStateBuilder().WithFile("A.cs").Build();

        Assert.Empty(ScopeTreeProjection.BuildStructure(Runs(), focusedRunId: null, AllExpanded));
        Assert.Empty(ScopeTreeProjection.BuildStructure(Runs(run), focusedRunId: null, AllExpanded));
        Assert.Empty(ScopeTreeProjection.BuildStructure(Runs(run), Guid.NewGuid(), AllExpanded));
    }

    /// <summary>The tree starts at the projects of the run of the Focus (the run row is in the heading, not in the tree). Projects of other runs are not shown.</summary>
    [Fact]
    public void BuildStructure_ShouldStartAtProjects_OfTheFocusedRunOnly()
    {
        var focused = new UiProjectStateBuilder().WithFile("A.cs").Build();
        var other = new UiProjectStateBuilder().WithFile("B.cs").WithFile("C.cs").Build();

        var nodes = ScopeTreeProjection.BuildStructure(Runs(focused, other), focused.RunId, AllExpanded);

        Assert.Equal([ScopeNodeKind.Project, ScopeNodeKind.File], nodes.Select(n => n.Key.Kind));
        Assert.Equal([1, 2], nodes.Select(n => n.Depth));
        Assert.All(nodes, node => Assert.Equal(focused.RunId, node.Key.RunId));
    }

    /// <summary>Files are shown in the order of the Instrumentation Map (reordering by hits would move the position the eye follows).</summary>
    [Fact]
    public void BuildStructure_ShouldKeepInstrumentationMapOrder_RegardlessOfHits()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("A.cs")
            .WithFile("B.cs")
            .WithFile("C.cs")
            .WithStatement(fileIndex: 2, startLine: 1, endLine: 1)
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .AtTick(100)
            .WithStatementHitAt(statementId: 0, lastHitSeq: 100)
            .WithStatementHitAt(statementId: 1, lastHitSeq: 99)
            .Build();

        var nodes = Structure(run);

        Assert.Equal([ScopeNodeKind.Project, ScopeNodeKind.File, ScopeNodeKind.File, ScopeNodeKind.File], nodes.Select(n => n.Key.Kind));
        Assert.Equal(["A.cs", "B.cs", "C.cs"], nodes.Where(n => n.Key.Kind == ScopeNodeKind.File).Select(n => n.Label));
        Assert.Equal([1, 2, 2, 2], nodes.Select(n => n.Depth));
    }

    /// <summary>What is under a collapsed node does not appear in the skeleton (the premise for drawing only the visible rows).</summary>
    [Fact]
    public void BuildStructure_ShouldOmitChildren_OfCollapsedNodes()
    {
        var run = new UiProjectStateBuilder().WithFile("A.cs").WithFile("B.cs").Build();
        var project = run.Projects.Single();

        var collapsedProject = ScopeTreeProjection.BuildStructure(Runs(run), run.RunId, new HashSet<ScopeNodeKey> { ScopeNodeKey.Project(run.RunId, project.BuildId) });
        Assert.Equal([ScopeNodeKind.Project], collapsedProject.Select(n => n.Key.Kind));
        Assert.False(collapsedProject[0].IsExpanded);
        Assert.True(collapsedProject[0].HasChildren);
    }

    /// <summary>The shade is the maximum intensity under it, and the length is the ratio of statements under it hit within the fade window (ui/overview.md「全体レイアウト」). The run row is the summary of all projects.</summary>
    [Fact]
    public void BuildRow_ShouldRollUpHeat_AsMaxIntensityAndHitRatio()
    {
        // A.cs: s0 (hot, age 0), s1 (cold, age 20) / B.cs: s2 (age 5)
        var run = new UiProjectStateBuilder()
            .WithFile("A.cs")
            .WithFile("B.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2)
            .WithStatement(fileIndex: 1, startLine: 1, endLine: 1)
            .AtTick(100)
            .WithStatementHitAt(statementId: 0, lastHitSeq: 100)
            .WithStatementHitAt(statementId: 1, lastHitSeq: 80)
            .WithStatementHitAt(statementId: 2, lastHitSeq: 95)
            .Build();
        var nodes = Structure(run);

        var fileA = ScopeTreeProjection.BuildRow(nodes[1], run, selectedBuildId: null, selectedFileIndex: null, isLiveRunRunning: true);
        Assert.Equal(10, fileA.Heat.Intensity);
        Assert.Equal(50, fileA.Heat.HitRatioPercent);

        var project = ScopeTreeProjection.BuildRow(nodes[0], run, null, null, isLiveRunRunning: true);
        Assert.Equal(10, project.Heat.Intensity);
        Assert.Equal(67, project.Heat.HitRatioPercent);

        Assert.Equal(project.Heat, Header(run).Heat);
    }

    /// <summary>A file without a hit history (last hit 0 = a sentinel) stays cold even while the tick is young.</summary>
    [Fact]
    public void BuildRow_ShouldKeepUnhitFileCold_WhileTickIsYoung()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("A.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .AtTick(2)
            .Build();
        var nodes = Structure(run);

        Assert.Equal(HeatSummary.Cold with { TotalStatements = 1 }, ScopeTreeProjection.BuildRow(nodes[1], run, null, null, isLiveRunRunning: true).Heat);
    }

    /// <summary>For a project without a `ProjectStableKey` (built without `.rtd`), only the project row has the mark (a state type in the project scope).</summary>
    [Fact]
    public void BuildRow_ShouldMarkProjectWithoutStableKey_OnProjectRowOnly()
    {
        var run = new UiProjectStateBuilder().WithProjectStableKey(string.Empty).WithFile("A.cs").Build();
        var nodes = Structure(run);

        Assert.False(Header(run).IsProjectKeyMissing);
        Assert.True(ScopeTreeProjection.BuildRow(nodes[0], run, null, null, isLiveRunRunning: true).IsProjectKeyMissing);
        Assert.False(ScopeTreeProjection.BuildRow(nodes[1], run, null, null, isLiveRunRunning: true).IsProjectKeyMissing);

        var keyed = new UiProjectStateBuilder().WithFile("A.cs").Build();
        Assert.False(ScopeTreeProjection.BuildRow(Structure(keyed)[0], keyed, null, null, isLiveRunRunning: true).IsProjectKeyMissing);
    }

    /// <summary>An ended run is not removed either (ending is a fact, not a reason to discard observation results). Only the file row is selected.</summary>
    [Fact]
    public void BuildRow_ShouldKeepTerminatedRun_AndMarkSelectedFile()
    {
        var run = new UiProjectStateBuilder().WithFile("A.cs").Build();
        run.MarkTerminated();
        var project = run.Projects.Single();
        var nodes = Structure(run);

        var runRow = Header(run);
        var fileRow = ScopeTreeProjection.BuildRow(nodes[1], run, project.BuildId, 0, isLiveRunRunning: false);

        Assert.False(runRow.IsRunning);
        Assert.False(runRow.IsSelected);
        Assert.True(fileRow.IsSelected);
    }

    /// <summary>There is one selection mark, on the row of the place of the Focus. If the place goes only as deep as the project, the project row; if a file is selected, only the file row.</summary>
    [Fact]
    public void BuildRow_ShouldMarkTheProjectRow_OnlyWhenThePlaceStopsAtTheProject()
    {
        var run = new UiProjectStateBuilder().WithFile("A.cs").Build();
        var buildId = run.Projects.Single().BuildId;
        var nodes = Structure(run);

        Assert.True(ScopeTreeProjection.BuildRow(nodes[0], run, buildId, null, isLiveRunRunning: true).IsSelected);
        Assert.False(ScopeTreeProjection.BuildRow(nodes[1], run, buildId, null, isLiveRunRunning: true).IsSelected);
        Assert.False(ScopeTreeProjection.BuildRow(nodes[0], run, buildId, 0, isLiveRunRunning: true).IsSelected);
        Assert.False(ScopeTreeProjection.BuildRow(nodes[0], run, null, null, isLiveRunRunning: true).IsSelected);
    }

    /// <summary>
    /// The ended mark is decided not by the run being drawn but by whether the live run with the same run id is alive (ui/overview.md「全体レイアウト」).
    /// For a run of a Recording, only the record has ended, so it is not shown as ended if the debuggee is still alive. A run not in live is shown as ended.
    /// The mark for not having switched is about run following, so it is not shown in a Recording.
    /// </summary>
    [Fact]
    public void BuildRuns_ShouldTakeLivenessFromLiveRuns_InRecording()
    {
        var live = RunAt(T0);
        var recordedAlive = new RunState(live.RunId, new RunSummary(1, "App.exe", "DEV-01", "App", string.Empty, T0));
        recordedAlive.MarkTerminated();
        var recordedGone = RunAt(T0.AddSeconds(1));
        recordedGone.MarkTerminated();

        var view = ScopeTreeProjection.BuildRuns([recordedAlive, recordedGone], [live], recordedGone.RunId, FocusMode.Recording, isListOpen: true);

        Assert.False(view.Focused!.IsRunning);
        Assert.Null(view.Focused.SuccessorCandidates);
        Assert.True(Assert.Single(view.Others).IsRunning);
    }

    /// <summary>The number of held threads adds up file → project → run (traceable even when collapsed). Infinite and finite are not mixed. 0 for a file that is not held.</summary>
    [Fact]
    public void BuildRow_ShouldRollUpHeldThreads_ToEveryAncestor()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("A.cs")
            .WithFile("B.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .WithStatement(fileIndex: 1, startLine: 1, endLine: 1)
            .WithStatement(fileIndex: 1, startLine: 2, endLine: 2)
            .AtTick(100)
            .WithHeld(statementId: 1, 7)
            .WithHeldLimits(statementId: 2, null, null, 500)
            .Build();

        var rows = Structure(run).Select(node => ScopeTreeProjection.BuildRow(node, run, selectedBuildId: null, selectedFileIndex: null, isLiveRunRunning: true)).ToList();

        Assert.Equal(new HeldCount(3, 1), Header(run).Held);
        Assert.Equal([new HeldCount(3, 1), HeldCount.None, new HeldCount(3, 1)], rows.Select(row => row.Held));
    }

    /// <summary>A project whose Map is not included in the Recording also appears in the skeleton (without children; its name is the last element of the `ProjectStableKey`). Its row gets a mark from the absence of the snapshot.</summary>
    [Fact]
    public void BuildStructure_ShouldListUnreadableProjects_WithoutChildren()
    {
        var readable = new UiProjectStateBuilder().WithFile("A.cs").Build();
        var runs = Recording(readable, new RecordingProjectSummary("Skipped", "src/Skipped", Guid.NewGuid(), 1, 10, BuildSnapshotSource.Complete, BuildSnapshotReason: null));

        var nodes = ScopeTreeProjection.BuildStructure(runs, readable.RunId, AllExpanded);

        // The order is by name ("Skipped" < "TestProject"). An unreadable project has no children.
        Assert.Equal([ScopeNodeKind.Project, ScopeNodeKind.Project, ScopeNodeKind.File], nodes.Select(node => node.Key.Kind));
        Assert.Equal("Skipped", nodes[0].Label);
        Assert.False(nodes[0].HasChildren);

        var run = runs.Runs.Single();
        Assert.True(ScopeTreeProjection.BuildRow(nodes[0], run, null, null, isLiveRunRunning: true).IsUnreadable);
        Assert.False(ScopeTreeProjection.BuildRow(nodes[1], run, null, null, isLiveRunRunning: true).IsUnreadable);
        Assert.False(Header(run).IsUnreadable);
    }

    /// <summary>The number of entries that could not be bound to the build is shown on the project row and adds up to the run row. Not shown on file rows (because they point to statements not in the Map).</summary>
    [Fact]
    public void BuildRow_ShouldShowUnboundCount_OnProjectAndRun()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("A.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(0), UiProjectStateBuilder.Unbound(9), UiProjectStateBuilder.Invalid(0))
            .Build();

        var rows = Structure(run).Select(node => ScopeTreeProjection.BuildRow(node, run, selectedBuildId: null, selectedFileIndex: null, isLiveRunRunning: true)).ToList();

        Assert.Equal(2, Header(run).UnboundCount);
        Assert.Equal([2, 0], rows.Select(row => row.UnboundCount));
    }

    /// <summary>The heading is the run of the Focus. The open/close arrow is there only with two or more runs, and only while open are the other runs shown, in the order of the read source.</summary>
    [Fact]
    public void BuildRuns_ShouldPutTheFocusedRunInTheHeader_AndListOthersOnlyWhenOpen()
    {
        var (a, b, c) = (RunAt(T0), RunAt(T0.AddSeconds(1)), RunAt(T0.AddSeconds(2)));
        RunState[] runs = [a, b, c];

        var closed = ScopeTreeProjection.BuildRuns(runs, runs, b.RunId, FocusMode.Live, isListOpen: false);
        Assert.Equal((b.RunId, true, false, true), (closed.Focused!.Node.Key.RunId, closed.Focused.Node.HasChildren, closed.Focused.Node.IsExpanded, closed.Focused.IsFocused));
        Assert.Empty(closed.Others);

        var open = ScopeTreeProjection.BuildRuns(runs, runs, b.RunId, FocusMode.Live, isListOpen: true);
        Assert.True(open.Focused!.Node.IsExpanded);
        Assert.Equal([a.RunId, c.RunId], open.Others.Select(row => row.Node.Key.RunId));
        Assert.All(open.Others, row => Assert.False(row.IsFocused));
        Assert.All(open.Others, row => Assert.Equal((ScopeNodeKind.Run, 1), (row.Node.Key.Kind, row.Node.Depth)));

        var single = ScopeTreeProjection.BuildRuns([a], [a], a.RunId, FocusMode.Live, isListOpen: true);
        Assert.False(single.Focused!.Node.HasChildren);
        Assert.Empty(single.Others);

        Assert.Null(ScopeTreeProjection.BuildRuns(runs, runs, focusedRunId: null, FocusMode.Live, isListOpen: true).Focused);
        Assert.Null(ScopeTreeProjection.BuildRuns(runs, runs, Guid.NewGuid(), FocusMode.Live, isListOpen: true).Focused);
    }

    /// <summary>Successor candidates are marked only when the run of the Focus has ended and it was not switched automatically (0 or several). With 1, the Policy switches, so they are not shown.</summary>
    [Fact]
    public void BuildRuns_ShouldReportSuccessorCandidates_OnlyWhenFollowDidNotHappen()
    {
        var old = RunAt(T0);
        old.MarkTerminated();
        RunState[] one = [old];
        RunState[] withOne = [old, RunAt(T0.AddSeconds(1))];
        RunState[] withTwo = [old, RunAt(T0.AddSeconds(1)), RunAt(T0.AddSeconds(2))];

        Assert.Equal(0, ScopeTreeProjection.BuildRuns(one, one, old.RunId, FocusMode.Live, isListOpen: false).Focused!.SuccessorCandidates);
        Assert.Null(ScopeTreeProjection.BuildRuns(withOne, withOne, old.RunId, FocusMode.Live, isListOpen: false).Focused!.SuccessorCandidates);
        Assert.Equal(2, ScopeTreeProjection.BuildRuns(withTwo, withTwo, old.RunId, FocusMode.Live, isListOpen: false).Focused!.SuccessorCandidates);
        Assert.All(ScopeTreeProjection.BuildRuns(withTwo, withTwo, old.RunId, FocusMode.Live, isListOpen: true).Others, row => Assert.Null(row.SuccessorCandidates));
    }

    private static IReadOnlyList<ScopeNode> Structure(RunState run) => ScopeTreeProjection.BuildStructure(Runs(run), run.RunId, AllExpanded);

    private static ScopeRow Header(RunState run) => ScopeTreeProjection.BuildRuns([run], [run], run.RunId, FocusMode.Live, isListOpen: false).Focused!;

    private static RunState RunAt(DateTimeOffset startedAt) =>
        new(Guid.NewGuid(), new RunSummary(1, "App.exe", "DEV-01", "App", string.Empty, startedAt));

    /// <summary>The live reader (unreadable projects do not occur).</summary>
    private static IObservationRuns Runs(params RunState[] runs)
    {
        var store = new StubObservationState();
        foreach (var run in runs)
        {
            store.Add(run);
        }

        return store;
    }

    /// <summary>The reader of an Opened Recording (a run with a snapshot + projects whose snapshot could not be made).</summary>
    private static IObservationRuns Recording(RunState run, params RecordingProjectSummary[] unreadable) =>
        new OpenedRecordingState(
            new RecordingSummary("rec-1", DateTimeOffset.UnixEpoch, null, []),
            [run],
            new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>> { [run.RunId] = unreadable },
            new StubRecordingHistorySource());
}
