using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Benchmarks.UI.UiDataFlowBenchmarkHarness;

namespace RealtimeDebugger.Tests.Benchmarks.UI;

/// <summary>
/// Measures the time and allocation per tick of the data flow on the UI side (copying the tick + update rules / Explorer projection / Code projection).
/// Reproduces the steady state (5 files active every tick) with a synthetic Map (500 files / 50,000 statements / 2,000 lines per file).
/// </summary>
/// <remarks>
/// <para>
/// The purpose is to know whether there is a regression and the order of magnitude; it has no threshold assertions.
/// It is separate from how the hot path benchmarks are run (docs/ja/development/benchmarks.md), and since the UI tick is 10Hz, it does not need BenchmarkDotNet-level precision.
/// </para>
/// <para>
/// It is explicit to exclude it from normal test runs. Example:
/// <c>dotnet run --project tests/Benchmarks/RealtimeDebugger.Tests.Benchmarks.csproj -c Release -- -class "RealtimeDebugger.Tests.Benchmarks.UI.UiDataFlowBenchmarks" -explicit only</c>
/// </para>
/// </remarks>
public sealed class UiDataFlowBenchmarks
{
    private static readonly Guid BuildA = Guid.Parse("1b1b1b1b-0000-4000-8000-00000000000a");
    private static readonly Guid BuildB = Guid.Parse("1b1b1b1b-0000-4000-8000-00000000000b");

    // The flush limit of the debuggee (TraceEventBuffer.DefaultCapacity) × 5 Locals variables = the worst case of Layer 2. About 8 hits each on 500 hot statements.
    private const int TraceHitsPerTick = 4_096;
    private const int VariablesPerHit = 5;
    // The Trace Log window: all of the Flight Recorder's default 3,000 ticks are filled. Sparse hits (4 per tick) are regarded as the steady state.
    private const int TraceLogTicks = 3_000;
    private const int TraceLogHitsPerTick = 4;
    // The visible range of the timeline: with 4 px per column and 1 tick per column, the number of ticks a 1,600 px screen requests (does not depend on the length of the window).
    private const int TimelineVisibleTicks = 400;
    private static readonly HashSet<TraceLogHitKey> NoExpanded = [];
    private static readonly HashSet<long> NoClosed = [];
    private static readonly HashSet<TraceLogFoldKey> NoOpenedFolds = [];

    [Fact(Explicit = true)]
    public void TickApplyAndProjections_ShouldBeMeasured()
    {
        var map = BuildMap();
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration(map));

        // tick 1: every file and every statement hits once (from then on, EnumerateFiles returns all files)
        store.ApplyTick(TickAt(map, tickSeq: 1, hotFileCount: FileCount), _ => ProjectSourceSnapshot.Unknown);

        var sourceLines = Enumerable.Range(1, LinesPerFile).Select(line => $"line {line}").ToList();
        ulong tickSeq = 1;

        var applyTick = Measure("apply-tick (copy + rules)", () =>
        {
            tickSeq++;
            store.ApplyTick(TickAt(map, tickSeq, HotFileCount), _ => ProjectSourceSnapshot.Unknown);
        });

        // Layer 2: measures in the worst case the rule that copies the diff folded by Observation to the store (the folding itself is covered by FlightRecorderHotPathBenchmarks).
        var latestValueChanges = LatestValueChanges();
        var applyTickWithHits = Measure($"apply-tick + {TraceHitsPerTick} trace hits (mirror changes)", () =>
        {
            tickSeq++;
            store.ApplyTick(TickAt(map, tickSeq, HotFileCount, latestValueChanges), _ => ProjectSourceSnapshot.Unknown);
        });

        // Explorer: measures separately the skeleton (only when projects are added or removed; made from a reader of the same form as live = without unreadable projects) and the heat of the headings and visible rows (every tick).
        var collapsed = new HashSet<ScopeNodeKey>();
        var scopeRuns = new StubObservationState();
        foreach (var liveRun in store.Runs)
        {
            scopeRuns.Add(liveRun);
        }

        var structure = ScopeTreeProjection.BuildStructure(scopeRuns, RunId, collapsed);
        var scopeStructure = Measure("scope-structure (all nodes)", () => ScopeTreeProjection.BuildStructure(scopeRuns, RunId, collapsed));
        var scopeRows = Measure("scope-rows (30 visible, incl. run/project rollup)", () =>
        {
            var visibleRun = store.FindRun(RunId)!;
            ScopeTreeProjection.BuildRuns(scopeRuns.Runs, scopeRuns.Runs, RunId, FocusMode.Live, isListOpen: false);
            for (var i = 0; i < 30; i++)
            {
                ScopeTreeProjection.BuildRow(structure[i], visibleRun, null, null, visibleRun.IsRunning);
            }
        });

        var run = store.FindRun(RunId)!;
        var project = run.FindProject(BuildId)!;
        var code = Measure("code-projection (hot file, 2000 lines)", () => CodeProjectionLines.All(project, run.TickSeq, fileIndex: 0, sourceLines));
        var codeRange = Measure("code-projection range (60 lines)", () => CodeProjectionLines.Range(project, run.TickSeq, fileIndex: 0, sourceLines, startLine: 901, count: 60));

        // Trace Log: building the index of the whole window (from scratch / sliding 1 tick and carrying over the previous / filtered by statement) and the 30 visible rows.
        var traceLogWindow = TraceLogWindow(project, firstTick: 1);
        var indexFull = Measure($"trace-log index ({TraceLogTicks} ticks x {TraceLogHitsPerTick} hits, full)", () => TraceLogProjection.BuildIndex(traceLogWindow, TraceLogFilter.None, NoExpanded, previous: null));
        var previousIndex = TraceLogProjection.BuildIndex(traceLogWindow, TraceLogFilter.None, NoExpanded, previous: null);
        var slidWindow = TraceLogWindow(project, firstTick: 2, reuseFrom: traceLogWindow);
        var indexSlide = Measure("trace-log index (slide 1 tick, reuse previous)", () => TraceLogProjection.BuildIndex(slidWindow, TraceLogFilter.None, NoExpanded, previousIndex));
        var indexFiltered = Measure("trace-log index (filter by statement, full)", () => TraceLogProjection.BuildIndex(traceLogWindow, new TraceLogFilter(0, null, 0), NoExpanded, previous: null));
        var traceLogRows = Measure("trace-log rows (30 visible at tail)", () =>
        {
            for (var i = previousIndex.RowCount - 30; i < previousIndex.RowCount; i++)
            {
                TraceLogProjection.RowAt(previousIndex, i);
            }
        });

        // The Trace Log tree: builds the sequence of rows from scratch for a window with the same amount of hits assigned to nodes (under one root, a node per tick and its child node; a sequence that is not folded).
        var (treeWindow, treeNodes) = TraceTreeBenchmarkWindow.Build(RunId, BuildA, project, TraceLogTicks, TraceLogHitsPerTick, StatementsPerFile);
        var treeIndex = Measure(
            $"trace-tree index ({TraceLogTicks} ticks x {TraceLogHitsPerTick} hits, {treeNodes.Count} nodes)",
            () => TraceTreeProjection.BuildIndex(treeWindow, TraceLogFilter.None, NoExpanded, NoClosed, NoOpenedFolds, TraceLogTicks, _ => treeNodes, TraceLogHead.None));
        var tree = TraceTreeProjection.BuildIndex(treeWindow, TraceLogFilter.None, NoExpanded, NoClosed, NoOpenedFolds, TraceLogTicks, _ => treeNodes, TraceLogHead.None);
        var treeRecycled = Measure(
            "trace-tree index (rebuild, recycle previous)",
            () => tree = TraceTreeProjection.BuildIndex(treeWindow, TraceLogFilter.None, NoExpanded, NoClosed, NoOpenedFolds, TraceLogTicks, _ => treeNodes, TraceLogHead.None, tree, isViewUnchanged: false));
        var (treeTick, spanCache) = ((ulong)TraceLogTicks, new ExecutionNodeSpanCache());
        var treeUnchanged = Measure(
            "trace-tree index (unchanged window, focus tick advanced)",
            () => tree = TraceTreeProjection.BuildIndex(treeWindow, TraceLogFilter.None, NoExpanded, NoClosed, NoOpenedFolds, ++treeTick, _ => treeNodes, TraceLogHead.None, tree, isViewUnchanged: true));
        var nodeSpan = Measure("focus-node span (root node, same window, recycled)", () => FocusNodePolicy.SpanOf([treeWindow[0].History.Records], 1, _ => treeNodes, spanCache));
        var hitNeighbors = Measure("values hit neighbors (same window)", () => ValuesProjection.Neighbors(treeWindow[0].History, 0, TraceLogTicks / 2, null));

        // The projection of Values (Watch), and the Code range projection with inline latest values (the snapshot after applying 4,096 hits; 500 hot statements have values).
        var focusedStatement = 0;
        var values = Measure("values-projection (1 statement, 5 vars)", () => ValuesProjection.Build(run, project, focusedStatement, isLiveRunRunning: true));
        var codeRangeWithValues = Measure("code-projection range (60 lines, inline values on)", () => CodeProjectionLines.Range(project, run.TickSeq, fileIndex: 0, sourceLines, startLine: 1, count: 60, focusedStatement, inlineValues: true));

        // One seek: puts the whole observation snapshot at tick T into the store's snapshot (the amount that runs every frame during continuous seeking; making the snapshot is covered by Observation).
        var snapshot = SeekSnapshot();
        var applySnapshot = Measure($"apply-snapshot (seek, {FileCount * StatementsPerFile} statements)", () => project.ApplySnapshot(snapshot));

        // Timeline: folds only the visible range into columns again (runs every tick in LIVE, and every frame while scrolling).
        var timelineActivities = new[] { TimelineActivityWindow() };
        var timelineTraces = new[] { TimelineTraceWindow() };
        var hitsUnit = new TimelineHitsUnit(TimelineHitsUnitKind.Statement, [focusedStatement]);
        var timeline = Measure(
            $"timeline-projection ({TimelineVisibleTicks} visible ticks)",
            () => TimelineProjection.Build(timelineActivities, timelineActivities[0], timelineTraces, run, hitsUnit, [], isRunEnded: false, from: 1, to: TimelineVisibleTicks, ticksPerColumn: 1));

        Report([applyTick, applyTickWithHits, scopeStructure, scopeRows, code, codeRange, indexFull, indexSlide, indexFiltered, traceLogRows, treeIndex, treeRecycled, treeUnchanged, nodeSpan, hitNeighbors, values, codeRangeWithValues, applySnapshot, timeline]);
    }

    /// <summary>The snapshot put by a seek: the observation snapshot at tick T where the hot statements (500) hit and each has the values of 5 variables.</summary>
    private static ObservationSnapshot SeekSnapshot()
    {
        const int statementCount = FileCount * StatementsPerFile;
        var recorder = new ProjectFlightRecorder(statementCount, new FlightRecorderRetention(RingTicks: 64, MemoryLimitBytes: 64L << 20, TraceMemoryLimitBytes: 64L << 20, CheckpointIntervalTicks: 0));
        var executed = new int[(statementCount + 31) / 32];
        var hits = new TraceHitEntry[HotFileCount * StatementsPerFile];
        for (var statementId = 0; statementId < hits.Length; statementId++)
        {
            executed[statementId / 32] |= 1 << (statementId % 32);
            var variables = new VariableNode[VariablesPerHit];
            for (var v = 0; v < variables.Length; v++)
            {
                variables[v] = new VariableNode($"local{v}", "System.Int32", (statementId * 31 + v).ToString(), VariableKind.Primitive, []);
            }

            hits[statementId] = new TraceHitEntry(BuildA, statementId, ThreadId: 1, DateTimeOffset.UnixEpoch, variables);
        }

        recorder.Record(executed, 1, DateTimeOffset.UnixEpoch);
        recorder.RecordTraceTick(1, DateTimeOffset.UnixEpoch, hits, []);

        return recorder.CaptureSnapshot(1)!;
    }

    /// <summary>The visible range of Layer 1 that the timeline folds: Activity Diffs for 400 ticks (every tick, 500 hot statements are set in a full-length bit string).</summary>
    private static ActivityTickHistory TimelineActivityWindow()
    {
        const int statementCount = FileCount * StatementsPerFile;
        var diffs = new ActivityDiff[TimelineVisibleTicks];
        for (var i = 0; i < diffs.Length; i++)
        {
            var executed = new int[(statementCount + 31) / 32];
            for (var statementId = 0; statementId < HotFileCount * StatementsPerFile; statementId++)
            {
                executed[statementId / 32] |= 1 << (statementId % 32);
            }

            var tick = (ulong)(i + 1);
            diffs[i] = new ActivityDiff(tick, DateTimeOffset.UnixEpoch.AddMilliseconds(tick * 100), executed);
        }

        return new ActivityTickHistory(1, TimelineVisibleTicks, diffs, retainedFromTickSeq: 1, latestObservedTickSeq: TimelineVisibleTicks);
    }

    /// <summary>The visible range of Layer 2 that the timeline turns into marks: one start of a wait every 100 ticks (a form where marks line up).</summary>
    private static TraceTickHistory TimelineTraceWindow()
    {
        var records = new TraceTickRecord[TimelineVisibleTicks];
        for (var i = 0; i < records.Length; i++)
        {
            var tick = (ulong)(i + 1);
            TraceEventEntry[] waits = tick % 100 == 0
                ? [new WaitStartEntry(BuildA, StatementId: 0, ThreadId: 1, DateTimeOffset.UnixEpoch.AddMilliseconds(tick * 100), LimitMs: null, Seq: tick)]
                : [];
            records[i] = new TraceTickRecord(tick, DateTimeOffset.UnixEpoch.AddMilliseconds(tick * 100), waits, []);
        }

        return new TraceTickHistory(1, TimelineVisibleTicks, records, retainedFromTickSeq: 1, latestObservedTickSeq: TimelineVisibleTicks);
    }

    /// <summary>The projection of the list of observation sets: 1,000 intent entries with all the binding and compile feedback of the run in focus (rebuilt every tick while the list is open).</summary>
    [Fact(Explicit = true)]
    public void ObservationSetsProjection_ShouldBeMeasured()
    {
        var map = BuildMap();
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration(map));
        store.ApplyTick(TickAt(map, tickSeq: 1, hotFileCount: FileCount), _ => ProjectSourceSnapshot.Unknown);

        var configuration = ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(1, AcceptedObservationConfiguration.FromSets([BenchmarkObservationConfiguration()])));
        foreach (var report in BindingReports())
        {
            store.ApplyBindingReport(report);
        }

        store.ApplyCompilationFeedback(CompilationFeedback());

        var run = store.FindRun(RunId)!;
        var rtdRoot = new RtdRootState(@"C:\repo\.rtd");
        var configurationList = Measure(
            $"configuration-list ({TracepointEntries + WatchExpressionEntries + WaitPointEntries} entries, bound)",
            () => ObservationSetsProjection.Build(configuration, rtdRoot, run));

        Report([configurationList]);
    }

    /// <summary>The records of the window: TraceLogTicks of them from firstTick. Passing reuseFrom shares the record references of overlapping ticks (the form when the window slides in the real app).</summary>
    private static IReadOnlyList<TraceLogSource> TraceLogWindow(RunProjectState project, ulong firstTick, IReadOnlyList<TraceLogSource>? reuseFrom = null)
    {
        var previous = reuseFrom?[0].History.Records;
        var records = new TraceTickRecord[TraceLogTicks];
        for (var i = 0; i < records.Length; i++)
        {
            var tick = firstTick + (ulong)i;
            var reused = previous?.FirstOrDefault(record => record.TickSeq == tick);
            if (reused is not null)
            {
                records[i] = reused;
                continue;
            }

            var hits = new TraceHitEntry[TraceLogHitsPerTick];
            for (var h = 0; h < hits.Length; h++)
            {
                hits[h] = new TraceHitEntry(BuildA, StatementId: (int)((tick + (ulong)h) % (HotFileCount * StatementsPerFile)), ThreadId: 1, DateTimeOffset.UnixEpoch.AddMilliseconds(tick * 100), [new VariableNode("x", "System.Int32", "1", VariableKind.Primitive, [])], Seq: (tick * TraceLogHitsPerTick) + (ulong)h + 1);
            }

            records[i] = new TraceTickRecord(tick, DateTimeOffset.UnixEpoch.AddMilliseconds(tick * 100), hits, []);
        }

        var last = firstTick + (ulong)TraceLogTicks - 1;
        return [new TraceLogSource(RunId, project, new TraceTickHistory(firstTick, last, records, retainedFromTickSeq: firstTick, latestObservedTickSeq: last))];
    }

    /// <summary>The worst case of the diff folded by Observation. Proportional to the number of updated statements, not of hits (several hits on the same statement are folded into one).</summary>
    private static IReadOnlyList<LatestTraceValueChange> LatestValueChanges()
    {
        var byStatement = new Dictionary<int, LatestTraceValueChange>();
        foreach (var hit in TraceHits())
        {
            byStatement[hit.StatementId] = new LatestTraceValueChange(hit.StatementId, new RecordedTraceValue(1, hit));
        }

        return [.. byStatement.Values];
    }

    /// <summary>The worst-case hits: they go around the hot statements in order and have 5 variables (depth 0 summary).</summary>
    private static IReadOnlyList<TraceHitEntry> TraceHits()
    {
        var hits = new TraceHitEntry[TraceHitsPerTick];
        for (var i = 0; i < hits.Length; i++)
        {
            var variables = new VariableNode[VariablesPerHit];
            for (var v = 0; v < variables.Length; v++)
            {
                variables[v] = new VariableNode($"local{v}", "System.Int32", (i * 31 + v).ToString(), VariableKind.Primitive, []);
            }

            hits[i] = new TraceHitEntry(BuildA, StatementId: i % (HotFileCount * StatementsPerFile), ThreadId: 1 + i % 4, DateTimeOffset.UnixEpoch.AddMilliseconds(i), variables);
        }

        return hits;
    }

    // The worst case of the list of observation sets: all 1,000 intent entries (500 Tracepoints + 300 Watch Expressions under them + 200 WaitPoints) are Bound, and the Watch Expressions also have feedback.
    private const int TracepointEntries = 500;
    private const int WatchExpressionEntries = 300;
    private const int WaitPointEntries = 200;

    private static string WatchExpressionText(int index) => $"locals[{index}].Value";

    /// <summary>500 rows in the `default` set. The first 300 rows have one expression, and the first 200 rows have an infinite wait (the list expands to 1 set heading + 500 rows + 300 expressions).</summary>
    private static ObservationSet BenchmarkObservationConfiguration()
    {
        var rows = new ObservationSetRow[TracepointEntries];
        for (var i = 0; i < rows.Length; i++)
        {
            string[] expressions = i < WatchExpressionEntries ? [WatchExpressionText(i)] : [];
            var wait = i < WaitPointEntries ? Timeout.InfiniteTimeSpan : (TimeSpan?)null;
            var anchor = new StatementAnchor($"File{i / StatementsPerFile}.cs", $"M{i % StatementsPerFile / (StatementsPerFile / MethodsPerFile)}", $"statement {i}", 0);
            rows[i] = new ObservationSetRow(InstrumentationMapFactory.DefaultProjectStableKey, i, TraceIntent.Of(expressions), wait, anchor);
        }

        return ObservationSet.Empty(ObservationSet.DefaultId) with { Rows = rows };
    }

    private static IReadOnlyList<BindingReportSnapshot> BindingReports()
    {
        var tracepoints = new BindingEntrySnapshot[TracepointEntries];
        for (var i = 0; i < tracepoints.Length; i++)
        {
            tracepoints[i] = new BindingEntrySnapshot(i, null, ObservationConfigurationEntryBindingStatus.Bound, null);
        }

        var watchExpressions = new BindingEntrySnapshot[WatchExpressionEntries];
        for (var i = 0; i < watchExpressions.Length; i++)
        {
            watchExpressions[i] = new BindingEntrySnapshot(i, WatchExpressionText(i), ObservationConfigurationEntryBindingStatus.Bound, null);
        }

        var waitPoints = new BindingEntrySnapshot[WaitPointEntries];
        for (var i = 0; i < waitPoints.Length; i++)
        {
            waitPoints[i] = new BindingEntrySnapshot(i, null, ObservationConfigurationEntryBindingStatus.Bound, null);
        }

        return
        [
            new BindingReportSnapshot(ObservationConfigurationKind.Tracepoint, 1, InstrumentationMapFactory.DefaultProjectStableKey, BuildId, tracepoints),
            new BindingReportSnapshot(ObservationConfigurationKind.WatchExpression, 1, InstrumentationMapFactory.DefaultProjectStableKey, BuildId, watchExpressions),
            new BindingReportSnapshot(ObservationConfigurationKind.WaitPoint, 1, InstrumentationMapFactory.DefaultProjectStableKey, BuildId, waitPoints),
        ];
    }

    private static ObservationConfigurationAppliedReport CompilationFeedback()
    {
        var results = new TraceValueExpressionCompilationResult[WatchExpressionEntries];
        for (var i = 0; i < results.Length; i++)
        {
            results[i] = new TraceValueExpressionCompilationResult(i, WatchExpressionText(i), TraceValueExpressionCompilationStatus.Accepted, string.Empty);
        }

        return new ObservationConfigurationAppliedReport(RunId, BuildId, InstrumentationMapFactory.DefaultProjectStableKey, 1, 0, results);
    }
}
