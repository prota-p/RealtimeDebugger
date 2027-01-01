using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Timeline;

/// <summary>Locks in the Projection of the timeline (folding of the visible range into columns, unit of the lower track, ruler, marks, boundaries) with windows built by hand. Drawing belongs to <c>TimelinePaneTests</c>.</summary>
public sealed class TimelineProjectionTests
{
    private const string RecordingId = "2026-09-09_120000";
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Columns are the visible range cut every ticksPerColumn, and the first tick of a column maps back to that column (the mapping click → tick → bar).</summary>
    [Fact]
    public void ColumnOf_ShouldPartitionTheVisibleRange_AndRoundTripThroughTickOfColumn()
    {
        const ulong from = 1_000;
        const ulong to = 1_009;

        // Cutting 10 ticks at 3 ticks per column makes the remaining 1 tick a column too.
        Assert.Equal(4, TimelineProjection.ColumnCount(from, to, ticksPerColumn: 3));
        for (var column = 0; column < 4; column++)
        {
            var tick = TimelineProjection.TickOfColumn(column, from, ticksPerColumn: 3);

            Assert.Equal(from + (ulong)column * 3, tick);
            Assert.Equal(column, TimelineProjection.ColumnOf(tick, from, to, ticksPerColumn: 3));
        }

        // Outside the range is fitted into the edge column.
        Assert.Equal(0, TimelineProjection.ColumnOf(from - 5, from, to, ticksPerColumn: 3));
        Assert.Equal(3, TimelineProjection.ColumnOf(to + 5, from, to, ticksPerColumn: 3));
    }

    /// <summary>Tick numbers are values carried by the debuggee and Recordings. For any width, the column count is 1 or more and does not exceed the limit (4,000,000 columns) (never overflows <c>int</c> into a negative number or 0).</summary>
    [Theory]
    [Trait("Threat", "tick-range")]
    [InlineData(1UL, 3_000_000_000UL, 1)]
    [InlineData(1UL, 4_294_967_296UL, 1)]
    [InlineData(0UL, ulong.MaxValue, 1)]
    [InlineData(0UL, ulong.MaxValue, 3)]
    [InlineData(1UL, 4_000_001UL, 1)]
    public void ColumnCount_ShouldStayWithinTheLimit_ForHugeTickRanges(ulong from, ulong to, int ticksPerColumn)
    {
        var columns = TimelineProjection.ColumnCount(from, to, ticksPerColumn);

        Assert.InRange(columns, 1, 4_000_000);
        // The last tick of the range fits in the last column.
        Assert.InRange(TimelineProjection.ColumnOf(to, from, to, ticksPerColumn), 0, columns - 1);
    }

    /// <summary>A width within the limit is not cut (positive control).</summary>
    [Fact]
    [Trait("Threat", "tick-range")]
    public void ColumnCount_ShouldNotClamp_WhenTheRangeFits()
    {
        Assert.Equal(4_000_000, TimelineProjection.ColumnCount(1, 4_000_000, ticksPerColumn: 1));
        Assert.Equal((1UL, 4_000_000UL), TimelineProjection.ClampWindow(1, 4_000_000, ticksPerColumn: 1));
    }

    /// <summary>For a window that does not fit on the horizontal axis, only the limit number of columns on the newer side is kept (advances the start; the end does not move).</summary>
    [Theory]
    [Trait("Threat", "tick-range")]
    [InlineData(1UL, 3_000_000_000UL, 1)]
    [InlineData(0UL, ulong.MaxValue, 1)]
    [InlineData(0UL, ulong.MaxValue, 3)]
    public void ClampWindow_ShouldKeepTheNewestColumns(ulong from, ulong to, int ticksPerColumn)
    {
        var window = TimelineProjection.ClampWindow(from, to, ticksPerColumn);

        Assert.Equal(to, window.To);
        Assert.True(window.From > from);
        Assert.Equal(TimelineProjection.MaxColumns, TimelineProjection.ColumnCount(window.From, window.To, ticksPerColumn));
    }

    /// <summary>The activity is the maximum size (popcount) of the Activity Diffs of the ticks in the column. A column without hits stays 0.</summary>
    [Fact]
    public void Build_ShouldFoldActivityIntoColumns_TakingTheMaxDiffSize()
    {
        // 2 ticks per column. Ticks 1 and 2 are column 0, tick 3 is column 1.
        var activity = Activity(from: 1, to: 8, retainedFrom: 0, Diff(1, 0b0001), Diff(2, 0b1011), Diff(3, 0b0010));

        var view = BuildOne(activity, null, Run(tickSeq: 8), TimelineHitsUnit.None, [], isRunEnded: false, from: 1, to: 8, ticksPerColumn: 2);

        Assert.Equal(TimelineTrackKind.Activity, view.Activity.Kind);
        Assert.Equal([3, 1, 0, 0], view.Activity.Samples);
        Assert.Equal(3, view.Activity.Max);
        Assert.Equal(2, view.TicksPerColumn);
    }

    /// <summary>The lower track is 1 if any statement of the unit is set (Layer 1 is lossless). All 0 if the unit is empty.</summary>
    [Fact]
    public void Build_ShouldMarkHits_ForAnyStatementOfTheUnit()
    {
        var activity = Activity(from: 1, to: 4, retainedFrom: 0, Diff(1, 0b0001), Diff(3, 0b0010), Diff(4, 0b1000));
        var method = new TimelineHitsUnit(TimelineHitsUnitKind.Method, [1, 3]);
        var statement = new TimelineHitsUnit(TimelineHitsUnitKind.Statement, [1]);

        var byMethod = BuildOne(activity, null, Run(tickSeq: 4), method, [], isRunEnded: false, from: 1, to: 4, ticksPerColumn: 1);
        var byStatement = BuildOne(activity, null, Run(tickSeq: 4), statement, [], isRunEnded: false, from: 1, to: 4, ticksPerColumn: 1);
        var none = BuildOne(activity, null, Run(tickSeq: 4), TimelineHitsUnit.None, [], isRunEnded: false, from: 1, to: 4, ticksPerColumn: 1);

        // The set of the method picks up both tick 3 (statement 1) and tick 4 (statement 3).
        Assert.Equal([0, 0, 1, 1], byMethod.Hits.Samples);
        Assert.Equal(TimelineHitsUnitKind.Method, byMethod.HitsUnit);
        Assert.Equal([0, 0, 1, 0], byStatement.Hits.Samples);
        Assert.Equal(1, byStatement.Hits.Max);
        Assert.Equal(0, none.Hits.Max);
        Assert.All(none.Hits.Samples, sample => Assert.Equal(0, sample));
    }

    /// <summary>Ruler ticks are placed at multiples of "the smallest round interval at which labels do not overlap" (50 ticks = 5 seconds at the default scale).</summary>
    [Fact]
    public void Build_ShouldPlaceRulerTicks_AtReadableIntervals()
    {
        var view = BuildOne(null, null, Run(tickSeq: 200), TimelineHitsUnit.None, [], isRunEnded: false, from: 30, to: 200, ticksPerColumn: 1);

        Assert.Equal([50UL, 100UL, 150UL, 200UL], view.RulerTicks);
        Assert.Equal(TimeSpan.FromSeconds(5), TimelineProjection.Elapsed(50));

        // At 10 ticks per column, 200 ticks fit in the same 80 px, so the interval becomes one step coarser.
        var zoomedOut = BuildOne(null, null, Run(tickSeq: 1_000), TimelineHitsUnit.None, [], isRunEnded: false, from: 1, to: 1_000, ticksPerColumn: 10);

        Assert.Equal([300UL, 600UL, 900UL], zoomedOut.RulerTicks);
    }

    /// <summary>Marks: start and end of the run, Freeze (the last tick of a Recording that contains this run), start and end of a wait (the tick they belong to), loss (a range).</summary>
    [Fact]
    public void Build_ShouldPlaceMarkers_ForRunEdgesFreezeWaitsAndLosses()
    {
        var trace = Trace(
            from: 1,
            to: 100,
            retainedFrom: 0,
            Record(10, [Start(), Start()], []),
            Record(20, [End(), End()], []),
            Record(30, [], [ObservationLossEntry.FromSource(BuildId, ObservationLossKind.TraceEvent, 25, 29, 7)]));
        var recordings = new[] { Recording(RunId, toTickSeq: 40), Recording(Guid.NewGuid(), toTickSeq: 50) };

        var view = BuildOne(null, trace, Run(tickSeq: 100, isRunning: false), TimelineHitsUnit.None, recordings, isRunEnded: true, from: 1, to: 100, ticksPerColumn: 1);

        Assert.Contains(new TimelineMarker(TimelineMarkerKind.RunStart, 1, null), view.Markers);
        Assert.Contains(new TimelineMarker(TimelineMarkerKind.RunEnd, 100, null), view.Markers);
        // A Recording of another run does not become a mark.
        Assert.Equal([new TimelineMarker(TimelineMarkerKind.Freeze, 40, null)], view.Markers.Where(marker => marker.Kind == TimelineMarkerKind.Freeze));
        // However many there are in the same tick, there is one mark per kind (start of wait, end of wait).
        Assert.Equal([new TimelineMarker(TimelineMarkerKind.WaitStart, 10, null)], view.Markers.Where(marker => marker.Kind == TimelineMarkerKind.WaitStart));
        Assert.Equal([new TimelineMarker(TimelineMarkerKind.WaitEnd, 20, null)], view.Markers.Where(marker => marker.Kind == TimelineMarkerKind.WaitEnd));
        Assert.Equal([new TimelineMarker(TimelineMarkerKind.Loss, 25, 29)], view.Markers.Where(marker => marker.Kind == TimelineMarkerKind.Loss));
    }

    /// <summary>One mark at the tick where the current set changed (from the switches that the record has; one even across different projects).</summary>
    [Fact]
    public void Build_ShouldPlaceAMarker_WhereTheCurrentSetSwitched()
    {
        var switched = new TraceTickRecord(30, DateTimeOffset.UnixEpoch.AddMilliseconds(3000), [], [], held: null, new ObservationSetRef("checkout", "Checkout"));
        var trace = Trace(from: 1, to: 100, retainedFrom: 0, Record(10, [Start()], []), switched);

        var view = BuildOne(null, trace, Run(tickSeq: 100, isRunning: true), TimelineHitsUnit.None, [], isRunEnded: false, from: 1, to: 100, ticksPerColumn: 1);

        Assert.Equal([new TimelineMarker(TimelineMarkerKind.SetSwitch, 30, null)], view.Markers.Where(marker => marker.Kind == TimelineMarkerKind.SetSwitch));
    }

    /// <summary>Marks outside the visible range are not drawn (facts elsewhere in the window appear when scrolled there).</summary>
    [Fact]
    public void Build_ShouldDropMarkers_OutsideTheVisibleRange()
    {
        var trace = Trace(
            from: 1,
            to: 300,
            retainedFrom: 0,
            Record(10, [Start()], []),
            Record(250, [Start()], []));
        var recordings = new[] { Recording(RunId, toTickSeq: 40) };

        var view = BuildOne(null, trace, Run(tickSeq: 300), TimelineHitsUnit.None, recordings, isRunEnded: false, from: 200, to: 300, ticksPerColumn: 1);

        // The visible range does not include tick 1, so runStart does not appear either (the left edge of the window is not the start of the run).
        Assert.Equal([new TimelineMarker(TimelineMarkerKind.WaitStart, 250, null)], view.Markers);
    }

    /// <summary>If the end of the run is not a fact (a run in a Recording is only "treated as ended"), runEnd does not appear.</summary>
    [Fact]
    public void Build_ShouldOmitRunEnd_WhenItIsNotAFact()
    {
        var view = BuildOne(null, null, Run(tickSeq: 300, isRunning: false), TimelineHitsUnit.None, [], isRunEnded: false, from: 200, to: 300, ticksPerColumn: 1);

        Assert.Empty(view.Markers);
    }

    /// <summary>Of the boundaries at the start of the windows, only those inside the visible range are shown (a boundary that overlaps the start is the left edge of the window itself).</summary>
    [Fact]
    public void Build_ShouldEmitBoundaries_OnlyAfterTheVisibleStart()
    {
        var activity = Activity(from: 100, to: 300, retainedFrom: 100);
        var trace = Trace(from: 100, to: 300, retainedFrom: 150);

        var view = BuildOne(activity, trace, Run(tickSeq: 300), TimelineHitsUnit.None, [], isRunEnded: false, from: 100, to: 300, ticksPerColumn: 1);

        Assert.Equal([new TimelineBoundary(TimelineBoundaryKind.Trace, 150)], view.Boundaries);
    }

    /// <summary>Display contents made from the same visible range and the same Focus are equal as values (the premise for the pane to skip redraws). Not equal if the contents of the columns differ.</summary>
    [Fact]
    public void Build_ShouldProduceEqualViews_ForTheSameVisibleRange()
    {
        var activity = Activity(from: 1, to: 8, retainedFrom: 0, Diff(1, 0b0001));
        var other = Activity(from: 1, to: 8, retainedFrom: 0, Diff(1, 0b0011));
        var unit = new TimelineHitsUnit(TimelineHitsUnitKind.Statement, [0]);

        var view = BuildOne(activity, null, Run(tickSeq: 8), unit, [], isRunEnded: false, from: 1, to: 8, ticksPerColumn: 1);

        Assert.Equal(view, BuildOne(activity, null, Run(tickSeq: 8), unit, [], isRunEnded: false, from: 1, to: 8, ticksPerColumn: 1));
        Assert.NotEqual(view, BuildOne(other, null, Run(tickSeq: 8), unit, [], isRunEnded: false, from: 1, to: 8, ticksPerColumn: 1));
        Assert.NotEqual(view, BuildOne(activity, null, Run(tickSeq: 7), unit, [], isRunEnded: false, from: 1, to: 8, ticksPerColumn: 1));
        // If the unit of the lower track changes, it is a different display content even with the same columns (the kind appears in the DOM).
        Assert.NotEqual(view, BuildOne(activity, null, Run(tickSeq: 8), TimelineHitsUnit.None, [], isRunEnded: false, from: 1, to: 8, ticksPerColumn: 1));
    }

    /// <summary>The upper track is the sum of all projects of the run (added per tick, then the maximum in the column). The lower track looks only at the history of the project of the Focus.</summary>
    [Fact]
    public void Build_ShouldSumActivityAcrossProjects_AndTakeHitsFromTheFocusedProject()
    {
        // 2 ticks per column. Project A: 1 statement at tick 1, 3 statements at tick 2. Project B: 2 statements at tick 2, 1 statement at tick 3.
        var a = Activity(from: 1, to: 4, retainedFrom: 0, Diff(1, 0b0001), Diff(2, 0b1011));
        var b = Activity(from: 1, to: 4, retainedFrom: 0, Diff(2, 0b0110), Diff(3, 0b0001));

        var view = TimelineProjection.Build([a, b], b, [], Run(tickSeq: 4), TimelineHitsUnit.Project, [], isRunEnded: false, from: 1, to: 4, ticksPerColumn: 2);

        // Column 0 is 3 + 2 of tick 2, and column 1 is 1 of tick 3.
        Assert.Equal([5, 1], view.Activity.Samples);
        Assert.Equal(5, view.Activity.Max);
        // The ticks in which statements of project B were executed are 2 and 3 (tick 1, in which only A ran, is not counted).
        Assert.Equal([1, 1], view.Hits.Samples);
        Assert.Equal(TimelineHitsUnitKind.Project, view.HitsUnit);

        // If the Focus does not reach a project, only the upper track appears.
        var runOnly = TimelineProjection.Build([a, b], null, [], Run(tickSeq: 4), TimelineHitsUnit.None, [], isRunEnded: false, from: 1, to: 4, ticksPerColumn: 2);
        Assert.Equal([5, 1], runOnly.Activity.Samples);
        Assert.Equal(0, runOnly.Hits.Max);
    }

    /// <summary>Marks are from the records of all projects of the run. There is one for the same kind in the same tick. The boundary is the newest of the starts of the projects.</summary>
    [Fact]
    public void Build_ShouldMergeMarkersAndBoundaries_AcrossProjects()
    {
        var traceA = Trace(from: 100, to: 300, retainedFrom: 120, Record(150, [Start()], []));
        var traceB = Trace(from: 100, to: 300, retainedFrom: 180, Record(150, [Start()], []), Record(200, [End()], []));
        var activityA = Activity(from: 100, to: 300, retainedFrom: 110);
        var activityB = Activity(from: 100, to: 300, retainedFrom: 130);

        var view = TimelineProjection.Build([activityA, activityB], null, [traceA, traceB], Run(tickSeq: 300), TimelineHitsUnit.None, [], isRunEnded: false, from: 100, to: 300, ticksPerColumn: 1);

        Assert.Equal([new TimelineMarker(TimelineMarkerKind.WaitStart, 150, null), new TimelineMarker(TimelineMarkerKind.WaitEnd, 200, null)], view.Markers);
        Assert.Equal([new TimelineBoundary(TimelineBoundaryKind.Activity, 130), new TimelineBoundary(TimelineBoundaryKind.Trace, 180)], view.Boundaries);
        Assert.Equal(130UL, TimelineProjection.RetainedFrom([activityA, activityB]));
        Assert.Null(TimelineProjection.RetainedFrom([]));
    }

    // A run with 1 project (the Focus is on that project too).
    private static TimelineView BuildOne(
        ActivityTickHistory? activity, TraceTickHistory? trace, RunState run, TimelineHitsUnit hitsUnit, IReadOnlyList<RecordingSummary> recordings, bool isRunEnded, ulong from, ulong to, int ticksPerColumn) =>
        TimelineProjection.Build(activity is null ? [] : [activity], activity, trace is null ? [] : [trace], run, hitsUnit, recordings, isRunEnded, from, to, ticksPerColumn);

    private static RunState Run(ulong tickSeq, bool isRunning = true)
    {
        var run = new RunState(RunId, new RunSummary(4242, "App.exe", "DEV-01", "App", string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", Map(), ProjectSourceSnapshot.Unknown));
        run.AdvanceTick(tickSeq, DateTimeOffset.UnixEpoch);
        if (!isRunning)
        {
            run.MarkTerminated();
        }

        return run;
    }

    private static ProjectInstrumentationMap Map() =>
        InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectStableKey: "src/App",
            files: [InstrumentationMapFactory.File("Worker.cs")],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, startLine: 4), InstrumentationMapFactory.Statement(fileId: 0, startLine: 8)]);

    private static ActivityTickHistory Activity(ulong from, ulong to, ulong retainedFrom, params ActivityDiff[] diffs) =>
        new(from, to, diffs, retainedFrom, latestObservedTickSeq: to);

    private static ActivityDiff Diff(ulong tickSeq, int executedBits) =>
        new(tickSeq, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100), [executedBits]);

    private static TraceTickHistory Trace(ulong from, ulong to, ulong retainedFrom, params TraceTickRecord[] records) =>
        new(from, to, records, retainedFrom, latestObservedTickSeq: to);

    private static TraceTickRecord Record(ulong tickSeq, TraceEventEntry[] waits, ObservationLossEntry[] losses) =>
        new(tickSeq, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100), TraceEventNumbering.Numbered(tickSeq, waits), losses);

    private static WaitStartEntry Start() => new(BuildId, StatementId: 0, ThreadId: 1, DateTimeOffset.UnixEpoch, LimitMs: null);

    private static WaitEndEntry End() => new(BuildId, StatementId: 0, ThreadId: 1, DateTimeOffset.UnixEpoch, WaitEndReason.Elapsed, WaitedMs: 10, LimitMs: 10);

    private static RecordingSummary Recording(Guid runId, ulong toTickSeq) =>
        new(
            RecordingId,
            DateTimeOffset.UnixEpoch,
            null,
            [new RecordingRunSummary(runId, 4242, "App.exe", DateTimeOffset.UnixEpoch, null, [new RecordingProjectSummary("App", "src/App", BuildId, 1, toTickSeq, BuildSnapshotSource.Complete, BuildSnapshotReason: null)], [], [])]);
}
