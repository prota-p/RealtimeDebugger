using RealtimeDebugger.Tests.Fixtures.Observation;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration.ObservationSetsProjectionHarness;
using static RealtimeDebugger.Tests.Unit.UI.Support.UiProjectStateBuilder;

namespace RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration;

/// <summary>
/// The projection of the observation sets pane: intent (the rows of the current set and the always-on `Screenshot`s) is primary, and the judgments of the focused run (binding, compile feedback, location) are secondary.
/// The heading and rows are only the current set, the `▾` list is all sets, and the always-on group is the `Screenshot`s of all projects.
/// </summary>
public sealed class ObservationSetsProjectionTests
{
    /// <summary>The location is shown next to the file, so the method name is the shortened form (ui/overview.md「全体レイアウト」).</summary>
    [Fact]
    public void Build_ShouldShortenMethodName_InLocation()
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("BlueEnemyTank.cs")
            .WithMethod(fileIndex: 0, "UnityDebuggee.BlueEnemyTank.TakeHit(Shell)", statementId: 0)
            .WithMethod(fileIndex: 0, "UnityDebuggee.BlueEnemyTank.Jolt()", statementId: 1)
            .WithStatement(0, startLine: 198, endLine: 198)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Bound(0))
            .Build();
        var configuration = StateOf(Default(Row("src/App", 0)));

        var view = ObservationSetsProjection.Build(configuration, Root, run);

        Assert.Equal("TakeHit(Shell)", view.Rows.Single().Location!.Method);
    }

    /// <summary>A row applies to all of the Statement Start of the statement it names, so the method in the location shows all statements of the Statement Start (only the tails are listed, separated by `/`).</summary>
    [Fact]
    public void Build_ShouldListEveryMethodOfThePlace_InLocation()
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("User.cs")
            .WithMethod(fileIndex: 0, "App.User.Name.get", statementId: 0)
            .WithMethod(fileIndex: 0, "App.User.Name.init", statementId: 1)
            .WithMethod(fileIndex: 0, "App.User.Describe()", statementId: 2)
            .WithStatement(0, startLine: 2, endLine: 2, startColumn: 5, endColumn: 16, methodIndex: 0)
            .WithStatement(0, startLine: 2, endLine: 2, startColumn: 5, endColumn: 16, methodIndex: 1)
            .WithStatement(0, startLine: 6, endLine: 6, startColumn: 9, endColumn: 20, methodIndex: 2)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Bound(1))
            .Build();
        var configuration = StateOf(Default(Row("src/App", 1)));

        var view = ObservationSetsProjection.Build(configuration, Root, run);

        Assert.Equal("Name.get/init", view.Rows.Single().Location!.Method);
    }

    /// <summary>
    /// The rows are only those of the current set (in configuration order). The content of other sets is not shown. `Screenshot`s are listed by project Key in the always-on group, separate from the rows.
    /// Even without a run, all of the intent is shown, without judgments and locations (outside the run).
    /// </summary>
    [Fact]
    public void Build_ShouldListOnlyTheRowsOfTheCurrentSet_AndTheScreenshotsApart_WithoutRun()
    {
        var configuration = StateOf(AcceptedObservationConfiguration.FromSets(
            [
                Set("lib", Row("src/Lib", 3)),
                Default(
                    Row("src/App", 1, "b.Count"),
                    Row("src/App", 0, "a", "a.Name") with { Wait = Timeout.InfiniteTimeSpan },
                    WaitRow("src/App", 2, TimeSpan.FromMilliseconds(250))),
            ],
            screenshots: [new ScreenshotEntry("src/App", ScreenshotTargetKind.Process)]));

        var view = ObservationSetsProjection.Build(configuration, Root, focusedRun: null);

        Assert.Equal(ObservationSet.DefaultId, view.Heading.SetId);
        Assert.Equal(
            [(1, true, true, (TimeSpan?)null, 1), (0, true, true, Timeout.InfiniteTimeSpan, 2), (2, false, false, TimeSpan.FromMilliseconds(250), 0)],
            view.Rows.Select(row => (row.StatementId, row.HasTrace, row.IsTracing, row.Wait, row.Expressions.Count)));
        Assert.All(view.Rows, row => Assert.Null(row.Binding));
        Assert.All(view.Rows, row => Assert.Null(row.Location));
        Assert.Equal(["src/App"], view.Screenshots.Select(item => item.ProjectStableKey));
        Assert.True(view.IsOutputAvailable);
        Assert.Null(view.PersistenceFailure);
    }

    /// <summary>The heading is the name, note, and number of rows of the current set (`Screenshot`s are not counted. They are always-on, outside the sets).</summary>
    [Fact]
    public void Build_ShouldDescribeTheCurrentSet_OnTheHeading()
    {
        var configuration = StateOf(AcceptedObservationConfiguration.FromSets(
            [
                Default(),
                Set("flow", Row("src/App", 1, "x", "y"), Row("src/App", 2)) with { Name = "Order flow", Note = "checkout" },
            ],
            "flow",
            screenshots: [new ScreenshotEntry("src/App", ScreenshotTargetKind.Process)]));

        var heading = ObservationSetsProjection.Build(configuration, Root, focusedRun: null).Heading;

        Assert.Equal(new ObservationSetHeading("flow", "Order flow", "checkout", RowCount: 2, Problems: 0), heading);
    }

    /// <summary>The `▾` list is all sets (in id order), with the name and number of rows. Only the row of the current set has the current mark.</summary>
    [Fact]
    public void Build_ShouldListEverySet_ForTheChooser_WithTheCurrentOneMarked()
    {
        var configuration = StateOf(AcceptedObservationConfiguration.FromSets(
            [Default(Row("src/App", 0)), Set("probe", Row("src/App", 1), Row("src/App", 2)) with { Name = "AI probe" }],
            "probe"));

        var sets = ObservationSetsProjection.Build(configuration, Root, focusedRun: null).Sets;

        Assert.Equal(
            [(ObservationSet.DefaultId, ObservationSet.DefaultId, 1, false), ("probe", "AI probe", 2, true)],
            sets.Select(set => (set.SetId, set.Name, set.RowCount, set.IsCurrent)));
    }

    /// <summary>A row whose value recording is off is also shown as a row (the expressions and wait remain).</summary>
    [Fact]
    public void Build_ShouldListASwitchedOffRow_WithItsExpressionsAndWait()
    {
        var configuration = StateOf(Default(Row("src/App", 1, "x") with { Trace = TraceIntent.Of("x") with { Enabled = false }, Wait = Timeout.InfiniteTimeSpan }));

        var row = ObservationSetsProjection.Build(configuration, Root, focusedRun: null).Rows.Single();

        Assert.Equal((true, false, Timeout.InfiniteTimeSpan, 1), (row.HasTrace, row.IsTracing, row.Wait!.Value, row.Expressions.Count));
    }

    /// <summary>
    /// If the focused run has the same project, the binding (looked up by statement and expression) and the location (file:line method in the Map) are attached. Unbound is not in the Map, so it has no location (this is its only visualization).
    /// Expressions are folded into the row, and the row holds the expressions rejected at compile.
    /// </summary>
    [Fact]
    public void Build_ShouldAttachBindingAndLocation_FromFocusedRun()
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("Worker.cs")
            .WithStatement(0, startLine: 5, endLine: 5)
            .WithStatement(0, startLine: 9, endLine: 9)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Bound(0), Unbound(42))
            .WithBinding(ObservationConfigurationKind.WatchExpression, Bound(0, "order.Total"))
            .WithBinding(ObservationConfigurationKind.WaitPoint, Bound(1))
            .WithCompilationFeedback(new TraceValueExpressionCompilationResult(0, "order.Total", TraceValueExpressionCompilationStatus.UnknownVariable, "order is not captured"))
            .Build();
        var configuration = StateOf(Default(
            Row("src/App", 0, "order.Total"),
            Row("src/App", 42),
            WaitRow("src/App", 1, TimeSpan.FromMilliseconds(250))));

        var view = ObservationSetsProjection.Build(configuration, Root, run);

        var project = run.Projects.Single();
        var bound = view.Rows.Single(row => row.StatementId == 0);
        Assert.Equal((ObservationConfigurationEntryBindingStatus.Bound, ObservationConfigurationEntryBindingStatus.Bound, (ObservationConfigurationEntryBindingStatus?)null), (bound.Binding, bound.TraceBinding, bound.WaitBinding));
        // The Map of the builder has no methods, so the method name is empty (if the Map has it, it is looked up from MethodMappings).
        Assert.Equal(new ObservationConfigurationLocation(run.RunId, project.BuildId, 0, "Worker.cs", 5, string.Empty, 0), bound.Location);
        var rejected = Assert.Single(bound.RejectedExpressions!);
        Assert.Equal(("order.Total", "order is not captured"), (rejected.Expression, rejected.ErrorSummary));

        var unbound = view.Rows.Single(row => row.StatementId == 42);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, unbound.Binding);
        Assert.Equal("statement not in map", unbound.BindingReason);
        Assert.Null(unbound.Location);

        var waiting = view.Rows.Single(row => row.StatementId == 1);
        Assert.Equal((ObservationConfigurationEntryBindingStatus.Bound, (ObservationConfigurationEntryBindingStatus?)null, ObservationConfigurationEntryBindingStatus.Bound), (waiting.Binding, waiting.TraceBinding, waiting.WaitBinding));
        Assert.Equal(9, waiting.Location!.Line);
        Assert.Equal(TimeSpan.FromMilliseconds(250), waiting.Wait);
    }

    /// <summary>The judgment of a row is the worse of the value recording and the wait (the reason also comes from that one). The breakdown is held separately.</summary>
    [Fact]
    public void Build_ShouldJudgeARow_AsTheWorseOfTraceAndWait()
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("A.cs")
            .WithStatement(0, 1, 1)
            .WithStatement(0, 2, 2)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Bound(0), Unbound(1))
            .WithBinding(ObservationConfigurationKind.WaitPoint, Invalid(0), Bound(1))
            .Build();
        var configuration = StateOf(Default(
            Row("src/App", 0) with { Wait = Timeout.InfiniteTimeSpan },
            Row("src/App", 1) with { Wait = Timeout.InfiniteTimeSpan }));

        var rows = ObservationSetsProjection.Build(configuration, Root, run).Rows;

        Assert.Equal(
            [(ObservationConfigurationEntryBindingStatus.Invalid, ObservationConfigurationEntryBindingStatus.Bound, ObservationConfigurationEntryBindingStatus.Invalid),
             (ObservationConfigurationEntryBindingStatus.Unbound, ObservationConfigurationEntryBindingStatus.Unbound, ObservationConfigurationEntryBindingStatus.Bound)],
            rows.Select(row => (row.Binding!.Value, row.TraceBinding!.Value, row.WaitBinding!.Value)));
        Assert.Equal("duplicate row", rows[0].BindingReason);
        Assert.Equal("statement not in map", rows[1].BindingReason);
    }

    /// <summary>The Invalid of one set having 2 rows for the same statement appears on both rows of the intent, with the same judgment on each (never silently remove one of them).</summary>
    [Fact]
    public void Build_ShouldShowBothDuplicateRows_AsInvalid()
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("A.cs")
            .WithStatement(0, 1, 1)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Invalid(0), Invalid(0))
            .Build();
        var configuration = StateOf(Default(Row("src/App", 0) with { Note = "first" }, Row("src/App", 0) with { Note = "second" }));

        var rows = ObservationSetsProjection.Build(configuration, Root, run).Rows;

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(ObservationConfigurationEntryBindingStatus.Invalid, row.Binding));
        Assert.Equal(["first", "second"], rows.Select(row => row.Note));
    }

    /// <summary>For an off row, neither the value recording nor the expressions are sent, so the judgment is null (it has no expression rejections either). The wait is sent, so it has a judgment. The location can be looked up from the intent, so it is attached.</summary>
    [Fact]
    public void Build_ShouldLeaveTheTraceAndExpressionsOfASwitchedOffRow_Unjudged()
    {
        var run = new UiProjectStateBuilder().WithProjectStableKey("src/App").WithFile("A.cs").WithStatement(0, 1, 1).WithStatement(0, 2, 2)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Bound(0))
            .WithBinding(ObservationConfigurationKind.WatchExpression, Bound(0, "x"))
            .WithBinding(ObservationConfigurationKind.WaitPoint, Invalid(1))
            .WithCompilationFeedback(new TraceValueExpressionCompilationResult(0, "x", TraceValueExpressionCompilationStatus.UnknownVariable, "x is not captured"))
            .Build();
        var configuration = StateOf(Default(
            Row("src/App", 0, "x") with { Trace = TraceIntent.Of("x") with { Enabled = false } },
            Row("src/App", 1) with { Trace = new TraceIntent(Enabled: false, []), Wait = Timeout.InfiniteTimeSpan }));

        var view = ObservationSetsProjection.Build(configuration, Root, run);

        var off = view.Rows.Single(row => row.StatementId == 0);
        Assert.Equal(((ObservationConfigurationEntryBindingStatus?)null, ObservationConfigurationUnjudged.NotSent, 0), (off.Binding, off.Unjudged!.Value, off.RejectedExpressions!.Count));
        Assert.NotNull(off.Location);
        var waiting = view.Rows.Single(row => row.StatementId == 1);
        Assert.Equal((ObservationConfigurationEntryBindingStatus.Invalid, (ObservationConfigurationEntryBindingStatus?)null, ObservationConfigurationEntryBindingStatus.Invalid), (waiting.Binding, waiting.TraceBinding, waiting.WaitBinding));
        Assert.Equal(1, view.Heading.Problems);
    }

    /// <summary>A project not in the focused run is outside the run (no judgment). Only projects in the same run get a judgment.</summary>
    [Fact]
    public void Build_ShouldLeaveProjectsOutsideTheRun_Unjudged()
    {
        var run = new UiProjectStateBuilder().WithProjectStableKey("src/App").WithFile("A.cs").WithStatement(0, 1, 1)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Bound(0)).Build();
        var configuration = StateOf(Default(Row("src/App", 0), Row("src/Lib", 0)));

        var rows = ObservationSetsProjection.Build(configuration, Root, run).Rows;

        Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, rows.Single(row => row.ProjectStableKey == "src/App").Binding);
        Assert.Null(rows.Single(row => row.ProjectStableKey == "src/Lib").Binding);
    }

    /// <summary>
    /// If the focused run has 2 builds with the same Key, both are judged, and the worst judgment (Unbound if one of them is Unbound) and "1 of 2 builds" are shown.
    /// The location is looked up from the build that ran last (it does not fluctuate with the order). If there is one build, the count is not added.
    /// </summary>
    [Fact]
    public void Build_ShouldJudgeEveryBuildOfTheKey_AndLocateInTheLatestOne()
    {
        var run = new UiProjectStateBuilder().WithProjectStableKey("src/App").WithFile("A.cs").WithStatement(0, startLine: 10, endLine: 10)
            .WithStatementHitAt(0, lastHitSeq: 5)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Bound(0)).Build();
        var newer = new UiProjectStateBuilder().WithProjectStableKey("src/App").WithFile("A.cs").WithStatement(0, startLine: 30, endLine: 30)
            .WithStatementHitAt(0, lastHitSeq: 50)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Unbound(0)).Build().Projects.Single();
        var configuration = StateOf(Default(Row("src/App", 0)));

        var single = ObservationSetsProjection.Build(configuration, Root, run).Rows.Single();
        run.GetOrAddProject(newer.BuildId, () => newer);
        var both = ObservationSetsProjection.Build(configuration, Root, run).Rows.Single();

        Assert.Equal((ObservationConfigurationEntryBindingStatus.Bound, (ObservationConfigurationBuildSpread?)null), (single.Binding, single.Builds));
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, both.Binding);
        Assert.Equal(new ObservationConfigurationBuildSpread(Effective: 1, Total: 2), both.Builds);
        Assert.Equal((newer.BuildId, 30), (both.Location!.BuildId, both.Location.Line));
    }

    /// <summary>State kind, debugger scope: the top of the pane holds the persistence failure and whether there is an output destination. Even when the intent is empty, `default`, which always exists, appears in the heading as the current set.</summary>
    [Fact]
    public void Build_ShouldCarryPersistenceFailure_AndOutputAvailability()
    {
        var failure = new ObservationConfigurationPersistenceFailure(ObservationConfigurationPersistenceFailureKind.Save, "disk full", DateTimeOffset.UnixEpoch);
        var configuration = ObservationConfigurationState.Empty.WithPersistence(new ObservationConfigurationPersistenceState(@"C:\repo\.rtd\config\sets", failure));

        var view = ObservationSetsProjection.Build(configuration, RtdRootState.Unavailable, focusedRun: null);

        Assert.Same(failure, view.PersistenceFailure);
        Assert.Equal(@"C:\repo\.rtd\config\sets", view.PersistenceDirectoryPath);
        Assert.False(view.IsOutputAvailable);
        Assert.Equal((ObservationSet.DefaultId, 0), (view.Heading.SetId, view.Heading.RowCount));
        Assert.Empty(view.Rows);
        Assert.Empty(view.Screenshots);
    }

    /// <summary>The vocabulary of Wait is the same as in the configuration file (an integer of milliseconds or `infinite`). Only the form is read; the range is left to the debugger.</summary>
    [Fact]
    public void WaitText_AndTryParseWait_ShouldRoundTrip_InFileVocabulary()
    {
        Assert.Equal("infinite", ObservationSetsProjection.WaitText(Timeout.InfiniteTimeSpan));
        Assert.Equal("250", ObservationSetsProjection.WaitText(TimeSpan.FromMilliseconds(250)));

        Assert.True(ObservationSetsProjection.TryParseWait(" Infinite ", out var infinite));
        Assert.Equal(Timeout.InfiniteTimeSpan, infinite);
        Assert.True(ObservationSetsProjection.TryParseWait("5000", out var outOfRange));
        Assert.Equal(TimeSpan.FromSeconds(5), outOfRange);
        Assert.False(ObservationSetsProjection.TryParseWait("250ms", out _));
        Assert.False(ObservationSetsProjection.TryParseWait("-1", out _));
        Assert.False(ObservationSetsProjection.TryParseWait(string.Empty, out _));
    }

    /// <summary>
    /// The number of problems is counted the same way as config in the status bar: a row counts as 1 for Unbound / Invalid, and expressions rejected at compile count per expression. Accepted expressions are not counted.
    /// Only the rows of the current set have judgments, so in the `▾` list only the row of the current set has a number of problems (null for the others).
    /// </summary>
    [Fact]
    public void Build_ShouldCountProblemsOfTheCurrentSet_OnTheHeadingAndItsChoice()
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("Worker.cs")
            .WithStatement(0, startLine: 5, endLine: 5)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Bound(0), Unbound(42))
            .WithCompilationFeedback(
                new TraceValueExpressionCompilationResult(0, "order.Total", TraceValueExpressionCompilationStatus.UnknownVariable, "order is not captured"),
                new TraceValueExpressionCompilationResult(0, "count", TraceValueExpressionCompilationStatus.Accepted, null))
            .Build();
        var configuration = StateOf(Default(Row("src/App", 0, "order.Total", "count"), Row("src/App", 42)), Set("probe", Row("src/App", 7)));

        var view = ObservationSetsProjection.Build(configuration, Root, run);

        Assert.Equal(2, view.Heading.Problems);
        Assert.Equal([(ObservationSet.DefaultId, (int?)2), ("probe", null)], view.Sets.Select(set => (set.SetId, set.Problems)));
    }

    /// <summary>A row has the mark of the threads held at its statement in the focused run (count, time held since, limit. The same as the heading of Values). None if no thread is held.</summary>
    [Fact]
    public void Build_ShouldCarryTheHeldMarker_OnTheRow()
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("Worker.cs")
            .WithStatement(0, startLine: 5, endLine: 5)
            .WithStatement(0, startLine: 6, endLine: 6)
            .WithHeld(statementId: 0, 7, 9)
            .Build();
        var view = ObservationSetsProjection.Build(StateOf(Default(Row("src/App", 0), Row("src/App", 1))), Root, run);

        Assert.Equal([new HeldMarker(new HeldCount(2, 0), DateTimeOffset.UnixEpoch, LimitMs: null), null], view.Rows.Select(row => row.Held));
    }

    /// <summary>
    /// The reasons for having no judgment are separated into 3: not sent (only rows whose value recording is off and that have no wait), the focused run does not have the project, and the report has not arrived.
    /// A row with a judgment has no reason. An always-on `Screenshot` is also outside the run if the focused run does not have its project.
    /// </summary>
    [Fact]
    public void Build_ShouldSayWhyAnItemHasNoJudgement()
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("Worker.cs")
            .WithStatement(0, startLine: 5, endLine: 5)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Bound(0))
            .WithScreenshotCoverage(ScreenshotCoverageState.Capturing, "App")
            .Build();
        var configuration = StateOf(AcceptedObservationConfiguration.FromSets(
            [
                Default(
                    Row("src/App", 0),
                    Row("src/App", 1, "x"),
                    Row("src/App", 2, "y") with { Trace = TraceIntent.Of("y") with { Enabled = false }, Wait = Timeout.InfiniteTimeSpan },
                    Row("src/App", 4) with { Trace = new TraceIntent(Enabled: false, []), Note = "later" },
                    Row("src/Other", 3)),
                Set("off", Row("src/App", 0)),
            ],
            screenshots: [new ScreenshotEntry("src/App", ScreenshotTargetKind.Process), new ScreenshotEntry("src/Other", ScreenshotTargetKind.Process)]));

        var view = ObservationSetsProjection.Build(configuration, Root, run);

        Assert.Equal(
            [null, ObservationConfigurationUnjudged.Pending, ObservationConfigurationUnjudged.Pending, ObservationConfigurationUnjudged.NotSent, (ObservationConfigurationUnjudged?)ObservationConfigurationUnjudged.NotInRun],
            view.Rows.Select(row => row.Unjudged));
        Assert.Equal([null, (ObservationConfigurationUnjudged?)ObservationConfigurationUnjudged.NotInRun], view.Screenshots.Select(item => item.Unjudged));
        Assert.Equal(ObservationConfigurationUnjudged.NotInRun, ObservationSetsProjection.Build(configuration, Root, focusedRun: null).Rows[0].Unjudged);
    }

    /// <summary>A row holds the text, file, and method of the statement it was placed on from the configuration (anchor). Rows of projects not in the run are readable too.</summary>
    [Fact]
    public void Build_ShouldCarryTheStatementTextFromTheAnchor_EvenWithoutARun()
    {
        var configuration = StateOf(Default(Row("src/App", 1) with { Anchor = new StatementAnchor("src/Worker.cs", "Worker.Run()", "Thread.Sleep(100);", 0) }));

        var row = ObservationSetsProjection.Build(configuration, Root, focusedRun: null).Rows.Single();

        Assert.Equal(("Thread.Sleep(100);", "src/Worker.cs", "Worker.Run()"), (row.StatementText, row.AnchorFile, row.AnchorMethod));
    }
}
