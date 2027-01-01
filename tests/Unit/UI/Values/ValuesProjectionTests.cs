using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Values;

/// <summary>Projection of Values (Watch): distinguishing the reasons for no value, identifying and ordering what comes from Watch Expressions, and the header (tick, real time, thread, whether the run is alive, held).</summary>
public sealed class ValuesProjectionTests
{
    [Fact]
    public void Build_ShouldReportNoStatement_WithoutFocus()
    {
        var run = Builder().Build();

        Assert.Equal(ValuesState.NoStatement, ValuesProjection.Build(run, Project(run), statementId: null, isLiveRunRunning: true).State);
        Assert.Equal(ValuesState.NoStatement, ValuesProjection.Build(null, null, statementId: 0, isLiveRunRunning: true).State);
    }

    /// <summary>
    /// The children of a recorded sequence are elements → status row (only when not everything was recorded). There is no `Raw view` (a recorded sequence cannot be reread).
    /// The status row has the mark of a recorded sequence, and has no count field and no `Read`.
    /// </summary>
    [Fact]
    public void ChildrenOf_ShouldListRecordedElementsThenTheStatusRow_WithoutRawView()
    {
        var labels = new ValueTreeLabels("Non-Public members", "Raw view");
        VariableNode Element(int i) => new($"[{i}]", "System.Int32", i.ToString(System.Globalization.CultureInfo.InvariantCulture), VariableKind.Primitive, []);
        var more = new VariableNode("this.Samples", "List`1", "Count = 2340", VariableKind.Object, [Element(0), Element(1)], Sequence: new SequenceState(SequenceStatus.Taken, 2340, More: true));
        var all = more with { Sequence = new SequenceState(SequenceStatus.Taken, 2, More: false) };

        var children = ValueNode.ChildrenOf(new ValueNode(more, ValueOrigin.WatchExpression, "this.Samples"), more, ValueSource.Recorded, null, labels);
        var complete = ValueNode.ChildrenOf(new ValueNode(all, ValueOrigin.WatchExpression, "this.Samples"), all, ValueSource.Recorded, null, labels);

        Assert.Equal(["this.Samples[0]", "this.Samples[1]", "this.Samples (sequence)"], children.Select(child => child.Expression));
        var status = children[^1].SequenceRow!;
        Assert.Equal((true, 2, 2340L), (status.IsRecorded, status.Shown, status.State.Count!.Value));
        Assert.All(children.Take(2), child => Assert.Equal(ValueSource.Recorded, child.Source));
        Assert.Equal(["this.Samples[0]", "this.Samples[1]"], complete.Select(child => child.Expression));
    }

    /// <summary>Separates the reasons for no value: "not set" if there is no Bound entry of a Tracepoint, "not hit yet" if there is.</summary>
    [Fact]
    public void Build_ShouldDistinguishNoTracepoint_FromNoHit()
    {
        var withoutTracepoint = Builder().Build();
        var withTracepoint = Builder().WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(statementId: 0)).Build();

        Assert.Equal(ValuesState.NoTracepoint, ValuesProjection.Build(withoutTracepoint, Project(withoutTracepoint), 0, isLiveRunRunning: true).State);
        Assert.Equal(ValuesState.NoHit, ValuesProjection.Build(withTracepoint, Project(withTracepoint), 0, isLiveRunRunning: true).State);
    }

    /// <summary>Watch Expression results come first in recorded order (the order they were set). The rest is Locals (arrival order). The record holds the origin, and the current intent is not looked at.</summary>
    [Fact]
    public void Build_ShouldOrderWatchExpressionResultsFirst_InRecordedOrder_ThenCaptureRoots()
    {
        var run = Builder()
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: "order.Total"), UiProjectStateBuilder.Bound(statementId: 0, expression: "order.Id"))
            .WithLatestHit(0, [Node("count", "3"), Node("order", "{Order}")], [Node("order.Total", "9.5"), Node("order.Id", "42")])
            .Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true);

        Assert.Equal(ValuesState.Recorded, view.State);
        Assert.Equal(["order.Total", "order.Id", "count", "order"], view.Roots.Select(root => root.Node.Name));
        Assert.Equal([ValueOrigin.WatchExpression, ValueOrigin.WatchExpression, ValueOrigin.Local, ValueOrigin.Local], view.Roots.Select(root => root.Origin));
        Assert.Equal("order.Total", view.Roots[0].Expression);
        Assert.Equal(ValueSource.Recorded, view.Roots[0].Source);
    }

    /// <summary>
    /// The record holds the origin: even an expression not in the intent (binding) is shown as an expression if it is in the record as an expression result (its value stays after removal).
    /// Conversely, even if the current intent has an expression of the same name, what was Locals in the record stays a variable (the expression is a separate row without a value). Only expressions in the current intent can be edited or removed.
    /// </summary>
    [Fact]
    public void Build_ShouldTakeOriginFromTheRecord_NotFromTheCurrentIntent()
    {
        var run = Builder()
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: "count"), UiProjectStateBuilder.Bound(statementId: 0, expression: "order.Id"))
            .WithLatestHit(0, [Node("count", "3")], [Node("order.Total", "9.5"), Node("order.Id", "42")])
            .Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true);

        Assert.Equal(
            [
                ("count", ValueOrigin.WatchExpression, true, ""),
                ("order.Id", ValueOrigin.WatchExpression, true, "42"),
                ("order.Total", ValueOrigin.WatchExpression, false, "9.5"),
                ("count", ValueOrigin.Local, false, "3"),
            ],
            view.Roots.Select(root => (root.Node.Name, root.Origin, root.IsEditable, root.Node.Summary)));
    }

    /// <summary>Locals are in the order variables → `this` → values whose summary is only a type name (arrival order within each group). Values does not shorten, and shows the full name as is.</summary>
    [Fact]
    public void Build_ShouldPutThisAndTypeNameOnlyRootsLast()
    {
        var run = Builder()
            .WithLatestValue(
                0,
                new VariableNode("this", "Shop.Program", "Shop.Program", VariableKind.Object, []),
                new VariableNode("cart", "Shop.Cart", "Shop.Cart", VariableKind.Object, []),
                Node("count", "3"),
                new VariableNode("order", "Shop.Order", "Order #42", VariableKind.Object, []),
                new VariableNode("items", "System.Collections.Generic.List`1[[Shop.Item, Shop]]", "System.Collections.Generic.List`1[Shop.Item]", VariableKind.Object, []))
            .Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true);

        Assert.Equal(["count", "order", "this", "cart", "items"], view.Roots.Select(root => root.Node.Name));
        Assert.Equal("Shop.Cart", view.Roots[3].Node.Summary);
    }

    /// <summary>Even if an expression is the very name of a Locals variable (`status`), `status` in the Locals group is not dropped (Locals are always all).</summary>
    [Fact]
    public void Build_ShouldKeepTheLocal_EvenWhenAnExpressionHasTheSameName()
    {
        var local = new VariableNode("status", "LoopStatus", "LoopStatus(1)", VariableKind.Object, []);
        var run = Builder()
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: "status"))
            .WithLatestHit(0, [local, Node("count", "3")], [local])
            .Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true);

        Assert.Equal(
            [("status", ValueOrigin.WatchExpression), ("status", ValueOrigin.Local), ("count", ValueOrigin.Local)],
            view.Roots.Select(root => (root.Node.Name, root.Origin)));
        Assert.Same(view.Roots[0].Node, view.Roots[1].Node);
    }

    /// <summary>
    /// A statement not hit yet (has a Tracepoint but no hit) has the same 2 groups: Watch is the statement's expressions in the current intent (one rejected by compile is a mark node), Locals is the names of the Map (`this` last).
    /// No row has a value or can be opened (<see cref="ValueNode.IsBeforeHit"/>). Expression rows can be edited and removed. Has the location of the statement for opening a menu from a row.
    /// </summary>
    [Fact]
    public void Build_ShouldListWatchExpressionsAndLocalNames_BeforeTheFirstHit()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4, locals: ["this", "calc", "iteration"])
            .AtTick(200)
            .WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(statementId: 0))
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: "calc.LastResult"), UiProjectStateBuilder.Bound(statementId: 0, expression: "bogus("))
            .WithCompilationFeedback(Compiled("bogus(", TraceValueExpressionCompilationStatus.ParseError, "unexpected end of expression"))
            .Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true);

        Assert.Equal(ValuesState.NoHit, view.State);
        Assert.Null(view.Header);
        Assert.Equal(
            [
                ("calc.LastResult", ValueOrigin.WatchExpression, true, true),
                ("bogus(", ValueOrigin.WatchExpression, false, true),
                ("calc", ValueOrigin.Local, true, false),
                ("iteration", ValueOrigin.Local, true, false),
                ("this", ValueOrigin.Local, true, false),
            ],
            view.Roots.Select(root => (root.Expression, root.Origin, root.IsBeforeHit, root.IsEditable)));
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, view.Roots[1].Feedback!.Status);
        Assert.All(view.Roots, root => Assert.Equal((string.Empty, 0), (root.Node.Summary, root.Node.Children.Count)));
        Assert.Equal(new ValuesStatement(run.RunId, Project(run).BuildId, 0, "Worker.cs", 4), view.NotHit);
    }

    /// <summary>
    /// A hit made with the setting not to record Locals: expression values are as usual, and the Locals group has only the names of the Map, like a statement not hit yet (no value, cannot be opened, can be made into expressions).
    /// The group heading tells the reason (<see cref="ValuesView.LocalsNotRecorded"/>). Not set for a hit that recorded them.
    /// </summary>
    [Fact]
    [Trait("Spec", "Spec.Trace.LocalsCanBeLeftOut")]
    public void Build_ShouldListLocalNamesWithoutValues_WhenTheHitDidNotRecordLocals()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4, locals: ["this", "calc", "iteration"])
            .AtTick(200)
            .WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(statementId: 0))
            .WithLatestHit(0, [], [Node("calc.LastResult", "30")], localsNotRecorded: true)
            .Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true);

        Assert.Equal((ValuesState.Recorded, true), (view.State, view.LocalsNotRecorded));
        Assert.Equal(
            [
                ("calc.LastResult", ValueOrigin.WatchExpression, false, "30"),
                ("calc", ValueOrigin.Local, true, ""),
                ("iteration", ValueOrigin.Local, true, ""),
                ("this", ValueOrigin.Local, true, ""),
            ],
            view.Roots.Select(root => (root.Expression, root.Origin, root.IsBeforeHit, root.Node.Summary)));
        Assert.All(view.Roots.Where(root => root.Origin == ValueOrigin.Local), root => Assert.True(root.CanWatch));

        var recorded = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4, locals: ["calc"])
            .AtTick(200)
            .WithLatestHit(0, [], [])
            .Build();
        var empty = ValuesProjection.Build(recorded, Project(recorded), 0, isLiveRunRunning: true);
        Assert.Equal((false, 0), (empty.LocalsNotRecorded, empty.Roots.Count));
    }

    /// <summary>The Locals names of a statement not hit yet are not shown when there is no Tracepoint (tells only the reason for no value).</summary>
    [Fact]
    public void Build_ShouldNotListLocalNames_WithoutATracepoint()
    {
        var run = new UiProjectStateBuilder().WithFile("Worker.cs").WithStatement(fileIndex: 0, startLine: 4, endLine: 4, locals: ["calc"]).AtTick(200).Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true);

        Assert.Equal((ValuesState.NoTracepoint, 0), (view.State, view.Roots.Count));
        Assert.Null(view.NotHit);
    }

    /// <summary>
    /// A Watch Expression rejected by compile cannot be evaluated by the debuggee and does not appear among the variables, so it is shown as a node without a value at its position in declaration order.
    /// Accepted expressions and expressions without feedback have no mark, and are name-only rows if the hit was recorded without them. A rejected one is never told as "not recorded".
    /// </summary>
    [Fact]
    public void Build_ShouldShowRejectedWatchExpressions_AsValuelessNodes_InDeclarationOrder()
    {
        var run = Builder()
            .WithBinding(
                ObservationConfigurationKind.WatchExpression,
                UiProjectStateBuilder.Bound(statementId: 0, expression: "order.Total"),
                UiProjectStateBuilder.Bound(statementId: 0, expression: "bogus("),
                UiProjectStateBuilder.Bound(statementId: 0, expression: "accepted.NoValue"),
                UiProjectStateBuilder.Bound(statementId: 0, expression: "pending.Expr"),
                UiProjectStateBuilder.Bound(statementId: 0, expression: "order.Id"))
            .WithCompilationFeedback(
                Compiled("order.Total", TraceValueExpressionCompilationStatus.Accepted),
                Compiled("bogus(", TraceValueExpressionCompilationStatus.ParseError, "unexpected end of expression"),
                Compiled("accepted.NoValue", TraceValueExpressionCompilationStatus.Accepted))
            .WithLatestHit(0, [Node("count", "3")], [Node("order.Total", "9.5"), Node("order.Id", "42")])
            .Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true);

        // Accepted (with a value) → rejection mark → accepted and waiting for feedback, which the hit was recorded without → value only → Locals.
        Assert.Equal(
            [("order.Total", null), ("bogus(", null), ("accepted.NoValue", WatchGap.NotRecorded), ("pending.Expr", WatchGap.NotRecorded), ("order.Id", null), ("count", (WatchGap?)null)],
            view.Roots.Select(root => (root.Node.Name, root.WatchGap)));
        var rejected = view.Roots[1];
        Assert.Equal((false, true), (rejected.IsBeforeHit, rejected.IsEditable));
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, rejected.Feedback!.Status);
        Assert.Equal((ValueOrigin.WatchExpression, "bogus(", string.Empty), (rejected.Origin, rejected.Expression, rejected.Node.Summary));
        Assert.Empty(rejected.Node.Children);
        Assert.All(view.Roots.Where(root => root.Node.Name != "bogus("), root => Assert.Null(root.Feedback));
    }

    /// <summary>The header is the tick, real time, and thread of the record, and the location. The end of the run and held are written alongside (the values stay).</summary>
    [Fact]
    public void Build_ShouldCarryHeader_WithRunStateAndHeld()
    {
        var run = Builder()
            .WithLatestValue(0, tickSeq: 120, threadId: 7, Node("x", "1"))
            .WithHeld(0, 7, 9)
            .Build();
        run.MarkTerminated();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: false);

        var header = view.Header!;
        Assert.Equal(("Worker.cs", 4, 0), (header.File, header.Line, header.StatementId));
        Assert.Equal((120UL, 7), (header.TickSeq, header.ThreadId));
        Assert.Equal(DateTimeOffset.UnixEpoch.AddMilliseconds(12_000), header.HitAt);
        Assert.False(header.IsRunRunning);
        Assert.Equal(new HeldMarker(new HeldCount(2, 0), DateTimeOffset.UnixEpoch, LimitMs: null), header.Held);
        Assert.Single(view.Roots);
    }

    /// <summary>If the last hit is before the retention boundary of Layer 2 and its record no longer remains, "unknown". Shown before separating by whether there is an intent (Tracepoint) (a blank in the facts).</summary>
    [Fact]
    [Trait("Spec", "Spec.Recording.LossIsNotAbsence")]
    public void Build_ShouldReportUnknown_BeforeTracepointReasons_WhenTheLastHitsTraceWasDropped()
    {
        var run = Builder().WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(statementId: 0)).Build();
        var project = Project(run);
        project.ApplySnapshot(UiProjectStateBuilder.DroppedTraceSnapshot());

        var view = ValuesProjection.Build(run, project, 0, isLiveRunRunning: true);

        Assert.Equal(ValuesState.Unknown, view.State);
        Assert.Null(view.Header);
        Assert.Empty(view.Roots);
    }

    /// <summary>A project of a Recording has no intent (binding), so the reason for no value is not given as "there is no Tracepoint" (there may have been one at the time).</summary>
    [Fact]
    public void Build_ShouldSayNotInRecording_InsteadOfNoTracepoint_ForRecordings()
    {
        var run = Builder().Build();

        Assert.Equal(ValuesState.NotInRecording, ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: false, isRecording: true).State);
    }

    /// <summary>If the seek target is outside the recorded range of this project, the values are cleared, and it says so (does not make values of an earlier tick look like the present ones).</summary>
    [Fact]
    public void Build_ShouldSayOutsideRecordedRange_AfterSeekingOutsideTheProjectsRange()
    {
        var run = Builder().WithLatestValue(0, Node("x", "1")).Build();
        Project(run).ClearOutsideRecordedRange();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: false, isRecording: true);

        Assert.Equal(ValuesState.OutsideRecordedRange, view.State);
        Assert.Empty(view.Roots);
    }

    /// <summary>
    /// A child that tells why the member list could not be made (a child without a name that cannot be evaluated) is not a member, so it has no expression and cannot be selected (does not let `p.` be added to Watch).
    /// A child with a getter exception is a real member, so it can be selected.
    /// </summary>
    [Fact]
    public void ExpansionFailureChild_ShouldBeTold_FromRealMembers()
    {
        var failure = new ValueNode(new VariableNode(string.Empty, string.Empty, "<members could not be read: InvalidOperationException>", VariableKind.Unspecified, [], EvaluationStatus.EvaluationThrew), ValueOrigin.Local, "p.");
        var getterThrew = new ValueNode(new VariableNode("Boom", "System.Int32", "<get threw InvalidOperationException>", VariableKind.Unspecified, []), ValueOrigin.Local, "p.Boom");

        Assert.True(failure.IsExpansionFailure);
        Assert.False(getterThrew.IsExpansionFailure);
    }

    /// <summary>A selected statement that is not in the Map is not "nothing selected".</summary>
    [Fact]
    public void Build_ShouldSayStatementNotInMap_ForAnIdOutsideTheMap()
    {
        var run = Builder().Build();

        Assert.Equal(ValuesState.StatementNotInMap, ValuesProjection.Build(run, Project(run), 7, isLiveRunRunning: true).State);
    }

    /// <summary>Whether the run is alive (whether Inspect is possible, the terminated badge) is that of the live run passed by the caller, not of the drawn run (a Recording is always treated as ended).</summary>
    [Fact]
    public void Build_ShouldTakeRunRunning_FromTheLiveRun_NotTheDrawnRun()
    {
        var run = Builder().WithLatestValue(0, Node("x", "1")).Build();
        run.MarkTerminated();

        Assert.True(ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true).Header!.IsRunRunning);
        Assert.False(ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: false).Header!.IsRunRunning);
    }

    /// <summary>The same snapshot gives views that are equal as values (the pane uses this to skip re-rendering).</summary>
    [Fact]
    public void Build_ShouldProduceEqualViews_FromTheSameSnapshot()
    {
        var run = Builder().WithLatestValue(0, Node("x", "1")).Build();

        Assert.Equal(ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true), ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true));
    }

    /// <summary>The header shows the location next to the file, so the method name is the short form (ui/overview.md「全体レイアウト」).</summary>
    [Fact]
    public void Build_ShouldShortenMethodName_InHeader()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("BlueEnemyTank.cs")
            .WithMethod(fileIndex: 0, "UnityDebuggee.BlueEnemyTank.TakeHit(Shell)", statementId: 0)
            .WithMethod(fileIndex: 0, "UnityDebuggee.BlueEnemyTank.Jolt()", statementId: 1)
            .WithStatement(fileIndex: 0, startLine: 198, endLine: 198)
            .AtTick(200)
            .WithLatestValue(0, Node("x", "1"))
            .Build();

        var header = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true).Header!;

        Assert.Equal(("BlueEnemyTank.cs", "TakeHit(Shell)"), (header.File, header.Method));
    }

    /// <summary>
    /// Without a hit of the Focus, the Latest Recorded Value (the last one if the same tick has 2 hits of the same statement). With a hit of the Focus, shows the values, tick, and thread of that hit
    /// (even a hit after the tick of the Focus). If the hit at that position is of another statement, falls back to the Latest Recorded Value.
    /// </summary>
    [Fact]
    public void Build_ShouldShowTheFocusHit_InsteadOfTheLatestValue()
    {
        var run = Builder().AtTick(100).WithLatestValue(0, tickSeq: 100, threadId: 1, Node("x", "last")).Build();
        var window = HitWindow();

        var latest = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true, focusHit: null, window: window);
        Assert.Equal((100UL, 1, "last"), (latest.Header!.TickSeq, latest.Header.ThreadId, latest.Roots.Single().Node.Summary));
        Assert.Equal(new ValuesHitPosition(100, 10001), latest.Header.PreviousHit);

        var first = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true, focusHit: new ValuesHitPosition(100, 10001), window: window);
        Assert.Equal((100UL, 3, "first"), (first.Header!.TickSeq, first.Header.ThreadId, first.Roots.Single().Node.Summary));

        var later = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true, focusHit: new ValuesHitPosition(150, 15001), window: window);
        Assert.Equal((150UL, "later"), (later.Header!.TickSeq, later.Roots.Single().Node.Summary));

        var otherStatement = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true, focusHit: new ValuesHitPosition(100, 10002), window: window);
        Assert.Equal((100UL, "last"), (otherStatement.Header!.TickSeq, otherStatement.Roots.Single().Node.Summary));
    }

    /// <summary>Even without a Latest Recorded Value, shows the values of the hit of the Focus if it is in the window (does not tell a reason for no value).</summary>
    [Fact]
    public void Build_ShouldShowTheFocusHit_EvenWithoutALatestValue()
    {
        var run = Builder().AtTick(100).Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true, focusHit: new ValuesHitPosition(100, 10003), window: HitWindow());

        Assert.Equal(ValuesState.Recorded, view.State);
        Assert.Equal((100UL, "last"), (view.Header!.TickSeq, view.Roots.Single().Node.Summary));
    }

    /// <summary>
    /// Previous and next in the header are the hits of the same statement before and after the shown hit (in the window, in number order, skipping hits of other statements). None at the ends.
    /// A hit after the tick of the Focus can also be "next".
    /// </summary>
    [Fact]
    public void Neighbors_ShouldBeTheSameStatementsHits_AroundTheShownHit()
    {
        var window = HitWindow();

        // The default (no number) is the last hit of this statement within the tick (10003).
        Assert.Equal(Pair(new(100, 10001), new(150, 15001)), ValuesProjection.Neighbors(window, 0, 100, null));
        Assert.Equal(Pair(null, new(100, 10003)), ValuesProjection.Neighbors(window, 0, 100, 10001));
        Assert.Equal(Pair(new(100, 10003), null), ValuesProjection.Neighbors(window, 0, 150, 15001));
        Assert.Equal(Pair(null, null), ValuesProjection.Neighbors(window, 1, 100, 10002));

        var run = Builder().AtTick(100).WithLatestValue(0, tickSeq: 100, threadId: 1, Node("x", "last")).Build();
        var header = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true, focusHit: new ValuesHitPosition(100, 10001), window: window).Header!;
        Assert.Equal(Pair(null, new(100, 10003)), (header.PreviousHit, header.NextHit));
        Assert.Null(ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true).Header!.NextHit);
    }

    /// <summary>Window (recorded range 1-150): hits of statement 0 (thread 3), statement 1, and statement 0 (thread 1) at tick 100, and a hit of statement 0 at tick 150, after the tick of the Focus (100).</summary>
    private static TraceTickHistory HitWindow()
    {
        TraceTickRecord[] records =
        [
            new(100, DateTimeOffset.UnixEpoch, TraceEventNumbering.Numbered(100, [HitOf(0, 3, "first"), HitOf(1, 1, "other"), HitOf(0, 1, "last")]), []),
            new(150, DateTimeOffset.UnixEpoch, TraceEventNumbering.Numbered(150, [HitOf(0, 1, "later")]), []),
        ];
        return new TraceTickHistory(1, 150, records, retainedFromTickSeq: 0, latestObservedTickSeq: 150);

        static TraceHitEntry HitOf(int statementId, int threadId, string value) =>
            new(Guid.Empty, statementId, threadId, DateTimeOffset.UnixEpoch, [Node("x", value)]);
    }

    private static (ValuesHitPosition? Previous, ValuesHitPosition? Next) Pair(ValuesHitPosition? previous, ValuesHitPosition? next) => (previous, next);

    /// <summary>
    /// Shows the values of the last recorded statement among those at the start of the statement of the Focus (get and init of a record), and the header is that statement (the method tells which one).
    /// If only init ran, the value of init is shown even when get is selected (like the fill, visible if any statement at the start ran).
    /// </summary>
    [Fact]
    public void Build_ShouldShowTheLastRecordedStatementOfTheStart()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("User.cs")
            .WithMethod(fileIndex: 0, "App.User.Name.get", statementId: 0)
            .WithMethod(fileIndex: 0, "App.User.Name.init", statementId: 1)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2, startColumn: 5, endColumn: 16, methodIndex: 0)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2, startColumn: 5, endColumn: 16, methodIndex: 1)
            .AtTick(200)
            .WithLatestValue(1, tickSeq: 150, threadId: 1, Node("value", "rtd"))
            .Build();

        var view = ValuesProjection.Build(run, Project(run), statementId: 0, isLiveRunRunning: true);

        Assert.Equal(ValuesState.Recorded, view.State);
        Assert.Equal(1, view.Header!.StatementId);
        Assert.EndsWith("init", view.Header.Method, StringComparison.Ordinal);
        Assert.Equal(["value"], view.Roots.Select(root => root.Node.Name));
    }

    private static UiProjectStateBuilder Builder() =>
        new UiProjectStateBuilder().WithFile("Worker.cs").WithStatement(fileIndex: 0, startLine: 4, endLine: 4).AtTick(200);

    private static RunProjectState Project(RunState run) => run.Projects.Single();

    private static VariableNode Node(string name, string summary) => new(name, "T", summary, VariableKind.Primitive, []);

    private static TraceValueExpressionCompilationResult Compiled(string expression, TraceValueExpressionCompilationStatus status, string errorSummary = "") =>
        new(StatementId: 0, expression, status, errorSummary);
}
