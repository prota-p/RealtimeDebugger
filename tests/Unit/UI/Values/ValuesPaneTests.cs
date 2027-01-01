using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;

using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.Tests.Unit.UI.Values;

/// <summary>Locks in the Values pane with a stub store and the real renderer (bUnit). The rules of the projection belong to <c>ValuesProjectionTests</c>.</summary>
public sealed class ValuesPaneTests
{
    private const string RecordingId = "2026-09-09_120000";
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Shows the recorded values of the statement of the Focus as a tree, and expanding a node shows its children directly under it. Redraws when a tick changes the snapshot.</summary>
    [Fact]
    public void ValuesPane_ShouldShowRecordedTree_ExpandNodes_AndFollowTicks()
    {
        using var context = CreateContext(out var store, out var focus);
        var order = new VariableNode("order", "Order", "{Order}", VariableKind.Object, [new VariableNode("Id", "System.Int32", "42", VariableKind.Primitive, [])]);
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: "order"))
            .WithLatestHit(0, [new VariableNode("count", "System.Int32", "3", VariableKind.Primitive, [])], [order])
            .Build();
        var project = run.Projects.Single();
        store.Add(run);
        focus.SelectFile(run.RunId, project.BuildId, fileIndex: 0);
        var cut = context.Render<ValuesPane>();

        Assert.Equal("noStatement", cut.Find("[data-pane-content=Values]").GetAttribute("data-values-state"));

        focus.SelectStatement(0);
        cut.WaitForAssertion(
            () =>
            {
                var pane = cut.Find("[data-pane-content=Values]");
                Assert.Equal("recorded", pane.GetAttribute("data-values-state"));
                Assert.Equal("0", pane.GetAttribute("data-stmt-id"));
                Assert.Equal(["order", "count"], cut.FindAll("[data-var-name]").Select(row => row.GetAttribute("data-var-name")));
                Assert.Equal("watch-expression", cut.Find("[data-var-expr='order']").GetAttribute("data-origin"));
            },
            UnitTimeouts.Hang);

        cut.Find("[data-var-expr='order'] [data-row-action=expand]").Click();
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("true", cut.Find("[data-var-expr='order']").GetAttribute("data-expanded"));
                var child = cut.Find("[data-var-expr='order.Id']");
                Assert.Equal("1", child.GetAttribute("data-depth"));
                Assert.Equal("watch-expression", child.GetAttribute("data-origin"));
            },
            UnitTimeouts.Hang);

        // When the next tick replaces the snapshot, shows the new value (keeps the expansion state).
        project.RecordLatestValue(
            0,
            new RecordedTraceValue(
                101,
                new TraceHitEntry(Guid.Empty, 0, 9, DateTimeOffset.UnixEpoch, [new VariableNode("count", "System.Int32", "4", VariableKind.Primitive, [])]) { WatchExpressions = [order] }));
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, run.RunId));
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("101", cut.Find("[data-pane-content=Values]").GetAttribute("data-tick"));
                Assert.Equal("4", cut.Find("[data-var-expr='count'] .var-summary").TextContent);
                Assert.Equal("true", cut.Find("[data-var-expr='order']").GetAttribute("data-expanded"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>
    /// An expression row is shown by its short name, and the hover and attributes have the full expression (coding-standards-ui.md「狭い画面の決まり」).
    /// An expression that starts with a variable name does not go under the variable either, and is shown by its short name in the expression group at the root level (casts are dropped).
    /// </summary>
    [Fact]
    public void ValuesPane_ShouldShowExpressionsByShortName_WithTheFullExpressionOnHover()
    {
        using var context = CreateContext(out var store, out var focus);
        const string Top = "((System.Collections.Generic.List<Claim>)((System.Security.Claims.ClaimsIdentity)principal.Identity).Claims)[0]";
        const string StartsWithVariable = "((Shop.Order)order).Id";
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: Top), UiProjectStateBuilder.Bound(statementId: 0, expression: StartsWithVariable))
            .WithLatestHit(
                0,
                [new VariableNode("order", "Order", "{Order}", VariableKind.Object, [])],
                [new VariableNode(Top, "Claim", "oid: 1", VariableKind.Object, []), new VariableNode(StartsWithVariable, "System.Int32", "42", VariableKind.Primitive, [])])
            .Build();
        var project = run.Projects.Single();
        store.Add(run);
        focus.SelectFile(run.RunId, project.BuildId, fileIndex: 0);
        focus.SelectStatement(0);
        var cut = context.Render<ValuesPane>();

        cut.WaitForAssertion(
            () =>
            {
                var top = cut.Find($"[data-var-expr='{Top}'] .var-name");
                Assert.Equal(("principal.Identity.Claims[0]", Top), (top.TextContent, top.GetAttribute("title")));
                var startsWithVariable = cut.Find($"[data-var-expr='{StartsWithVariable}']");
                Assert.Equal("0", startsWithVariable.GetAttribute("data-depth"));
                Assert.Equal(("order.Id", StartsWithVariable), (startsWithVariable.QuerySelector(".var-name")!.TextContent, startsWithVariable.QuerySelector(".var-name")!.GetAttribute("title")));
                Assert.Equal([Top, StartsWithVariable, "order"], cut.FindAll("[data-depth='0']").Select(row => row.GetAttribute("data-var-name")));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>Non-public children are grouped into one "Non-Public members" after the public ones. The fold has no expression and cannot be selected, and the expressions of the children inside connect directly to the parent.</summary>
    [Fact]
    public void ValuesPane_ShouldFoldNonPublicChildren_IntoOneGroup()
    {
        using var context = CreateContext(out var store, out var focus);
        var home = new VariableNode("this", "Home", "{Home}", VariableKind.Object,
        [
            new VariableNode("Title", "System.String", "Home", VariableKind.String, []),
            new VariableNode("_count", "System.Int32", "42", VariableKind.Primitive, [], IsNonPublic: true),
        ]);
        var run = new UiProjectStateBuilder()
            .WithFile("Home.razor")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .WithLatestValue(0, home)
            .Build();
        var project = run.Projects.Single();
        store.Add(run);
        focus.SelectFile(run.RunId, project.BuildId, fileIndex: 0);
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='this']")), UnitTimeouts.Hang);

        cut.Find("[data-var-expr='this'] [data-row-action=expand]").Click();
        cut.WaitForAssertion(
            () =>
            {
                // After the recorded children comes the boundary row to the values read later.
                Assert.Equal(["this", "Title", "Non-Public members", "Read members now"], cut.FindAll("[data-var-name]").Select(row => row.GetAttribute("data-var-name")));
                var group = cut.Find("[data-var-group=non-public]");
                Assert.Null(group.GetAttribute("data-var-expr"));
                Assert.Equal("false", group.GetAttribute("data-expanded"));
            },
            UnitTimeouts.Hang);

        // Selecting the fold does not select an expression (not a candidate for adding to Watch).
        cut.Find("[data-var-group=non-public]").Click();
        Assert.Equal(string.Empty, cut.Find("[data-inspect-expression]").GetAttribute("data-inspect-expression"));

        cut.Find("[data-var-group=non-public] [data-row-action=expand]").Click();
        cut.WaitForAssertion(
            () =>
            {
                var child = cut.Find("[data-var-expr='this._count']");
                Assert.Equal("2", child.GetAttribute("data-depth"));
                Assert.Equal("42", child.QuerySelector(".var-summary")!.TextContent);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>The expression of a child that cannot be bound by the static type (NeedsCast) is composed by casting the parent expression to the type the debuggee specified. The same rule applies to base members and inside "Non-Public members".</summary>
    [Fact]
    public void ValuesPane_ShouldCastTheParentExpression_ForChildrenTheStaticTypeCannotBind()
    {
        using var context = CreateContext(out var store, out var focus);
        var weapon = new VariableNode("w", "Game.Laser", "Game.Laser", VariableKind.Object,
        [
            new VariableNode("Damage", "System.Int32", "7", VariableKind.Primitive, []),
            new VariableNode("Heat", "System.Single", "1.5", VariableKind.Primitive, [], NeedsCast: true),
            new VariableNode("_cooler", "Game.Cooler", "Game.Cooler", VariableKind.Object, [], IsNonPublic: true, NeedsCast: true),
        ],
        ChildCastTypeName: "Game.Laser");
        var run = new UiProjectStateBuilder()
            .WithFile("Weapon.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .WithLatestValue(0, weapon)
            .Build();
        var project = run.Projects.Single();
        store.Add(run);
        focus.SelectFile(run.RunId, project.BuildId, fileIndex: 0);
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='w']")), UnitTimeouts.Hang);

        cut.Find("[data-var-expr='w'] [data-row-action=expand]").Click();
        cut.WaitForAssertion(
            () =>
            {
                Assert.NotEmpty(cut.FindAll("[data-var-expr='w.Damage']"));
                Assert.NotEmpty(cut.FindAll("[data-var-expr='((Game.Laser)w).Heat']"));
            },
            UnitTimeouts.Hang);

        cut.Find("[data-var-group=non-public] [data-row-action=expand]").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='((Game.Laser)w)._cooler']")), UnitTimeouts.Hang);
    }

    /// <summary>Shows an empty state for each reason why there is no value, and indicates the end of the run and held by badges in the header.</summary>
    [Fact]
    public void ValuesPane_ShouldShowEmptyStates_AndBadges()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .WithStatement(fileIndex: 0, startLine: 5, endLine: 5)
            .WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(statementId: 1))
            .WithLatestValue(0, new VariableNode("x", "T", "1", VariableKind.Primitive, []))
            .WithHeld(0, 7)
            .Build();
        var project = run.Projects.Single();
        run.MarkTerminated();
        store.Add(run);
        focus.SelectFile(run.RunId, project.BuildId, fileIndex: 0);
        var cut = context.Render<ValuesPane>();

        focus.SelectStatement(1);
        cut.WaitForAssertion(() => Assert.Equal("noHit", cut.Find("[data-pane-content=Values]").GetAttribute("data-values-state")), UnitTimeouts.Hang);
        Assert.NotEmpty(cut.FindAll(".empty-state"));

        focus.SelectStatement(0);
        cut.WaitForAssertion(
            () =>
            {
                var pane = cut.Find("[data-pane-content=Values]");
                Assert.Equal("recorded", pane.GetAttribute("data-values-state"));
                Assert.Equal("false", pane.GetAttribute("data-run-running"));
                Assert.Equal("true", pane.GetAttribute("data-held"));
                Assert.NotEmpty(cut.FindAll("[data-values-badge=terminated]"));
                Assert.NotEmpty(cut.FindAll("[data-values-badge=held]"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>A statement that waited recently has a waited badge in the header (decays by the same formula as the mark in Code, and disappears after leaving the window).</summary>
    [Fact]
    public void ValuesPane_ShouldShowWaitedBadge_WhileTheWaitIsInsideTheWindow()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .AtTick(100)
            .WithLatestValue(0, new VariableNode("x", "T", "1", VariableKind.Primitive, []))
            .WithWaited(statementId: 0, tickSeq: 98, waitMs: 300)
            .Build();
        var project = run.Projects.Single();
        store.Add(run);
        focus.SelectFile(run.RunId, project.BuildId, fileIndex: 0);
        var cut = context.Render<ValuesPane>();

        focus.SelectStatement(0);
        cut.WaitForAssertion(
            () =>
            {
                var pane = cut.Find("[data-pane-content=Values]");
                Assert.Equal("true", pane.GetAttribute("data-waited"));
                Assert.Equal("300", pane.GetAttribute("data-waited-ms"));
                Assert.NotEmpty(cut.FindAll("[data-values-badge=waited]"));
            },
            UnitTimeouts.Hang);

        // After leaving the window (10 ticks), the mark disappears (it stays in the dictionary).
        run.AdvanceTick(108, DateTimeOffset.UnixEpoch);
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, run.RunId));

        cut.WaitForAssertion(
            () =>
            {
                Assert.Null(cut.Find("[data-pane-content=Values]").GetAttribute("data-waited"));
                Assert.Empty(cut.FindAll("[data-values-badge=waited]"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>Inspect goes to live even while viewing a Recording. Whether it can is decided by whether the live run with the same run id is alive, not by the run of the Recording (always treated as ended).</summary>
    [Fact]
    public void ValuesPane_InRecording_ShouldFollowTheLiveRun_ForInspectAndTerminatedBadge()
    {
        using var context = CreateContext(out var store, out var focus);
        var opened = OpenedRecording();
        store.OpenedRecording =opened;
        var live = new RunState(RunId, new RunSummary(4242, "App.exe", "DEV-01", "App", string.Empty, DateTimeOffset.UnixEpoch));
        store.Add(live);
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: 0, tickSeq: 100);

        var cut = context.Render<ValuesPane>();

        var pane = cut.Find("[data-pane-content=Values]");
        Assert.Equal("recorded", pane.GetAttribute("data-values-state"));
        Assert.Equal("true", pane.GetAttribute("data-run-running"));
        Assert.Equal("true", pane.GetAttribute("data-inspect-enabled"));
        Assert.Empty(cut.FindAll("[data-values-badge=terminated]"));

        // When the debuggee ends, Inspect is disabled even while viewing the same tick of the same Recording.
        live.MarkTerminated();
        store.Raise(new ObservationChange(ObservationChangeKind.RunTerminated, RunId));
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("false", cut.Find("[data-pane-content=Values]").GetAttribute("data-inspect-enabled"));
                Assert.NotEmpty(cut.FindAll("[data-values-badge=terminated]"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>If the same run is not in live (only a Recording is open), Inspect is disabled.</summary>
    [Fact]
    public void ValuesPane_InRecording_ShouldDisableInspect_WithoutALiveRun()
    {
        using var context = CreateContext(out var store, out var focus);
        store.OpenedRecording =OpenedRecording();
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: 0, tickSeq: 100);

        var cut = context.Render<ValuesPane>();

        var pane = cut.Find("[data-pane-content=Values]");
        Assert.Equal("recorded", pane.GetAttribute("data-values-state"));
        Assert.Equal("false", pane.GetAttribute("data-inspect-enabled"));
        Assert.NotEmpty(cut.FindAll("[data-inspect-note]"));
    }

    /// <summary>If the record of the last hit is before the retention boundary and no longer remains, shows "unknown" (distinguished from not hit yet).</summary>
    [Fact]
    public void ValuesPane_ShouldShowUnknownState_WhenTheRecordedTraceIsGone()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .Build();
        var project = run.Projects.Single();
        project.ApplySnapshot(UiProjectStateBuilder.DroppedTraceSnapshot());
        store.Add(run);
        focus.SelectFile(run.RunId, project.BuildId, fileIndex: 0);
        var cut = context.Render<ValuesPane>();

        focus.SelectStatement(0);

        cut.WaitForAssertion(() => Assert.Equal("unknown", cut.Find("[data-pane-content=Values]").GetAttribute("data-values-state")), UnitTimeouts.Hang);
        Assert.NotEmpty(cut.FindAll(".empty-state"));
    }

    /// <summary>
    /// "Previous hit" and "next hit" select the hits before and after of the same statement (it becomes the hit of the Focus, pinned to its tick). The values and the tick in the header are those of that hit. Cannot be clicked at the ends.
    /// </summary>
    [Fact]
    public void ValuesPane_ShouldStepToThePreviousAndNextHit_OfTheSameStatement()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .WithStatement(fileIndex: 0, startLine: 8, endLine: 8)
            .AtTick(100)
            .WithLatestValue(0, tickSeq: 100, threadId: 1, Value("b"))
            .Build();
        var project = run.Projects.Single();
        store.Add(run);
        TraceTickRecord[] records =
        [
            new(90, DateTimeOffset.UnixEpoch, TraceEventNumbering.Numbered(90, [HitOf(0, "a"), HitOf(1, "other")]), []),
            new(100, DateTimeOffset.UnixEpoch, TraceEventNumbering.Numbered(100, [HitOf(0, "b")]), []),
        ];
        store.TraceTickHistorySource = (_, _, from, to) => new TraceTickHistory(from, to, records, retainedFromTickSeq: 0, latestObservedTickSeq: to);
        focus.SelectFile(run.RunId, project.BuildId, fileIndex: 0);
        focus.SelectStatement(0);
        var cut = context.Render<ValuesPane>();

        // The place in the heading is the canonical form of a location (file:line), and the statementId is in the hover.
        Assert.Equal("Worker.cs:4", cut.Find(".values-location").TextContent);
        Assert.Contains("statement 0", cut.Find(".values-location").GetAttribute("title"), StringComparison.Ordinal);

        // While viewing the latest, it is the newest hit (tick 100). There is a previous one, and no next one.
        Assert.Equal("100", cut.Find("[data-pane-content=Values]").GetAttribute("data-tick"));
        Assert.Null(cut.Find("[data-pane-content=Values]").GetAttribute("data-focus-hit"));
        Assert.False(cut.Find("[data-hit-step=previous]").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-hit-step=next]").HasAttribute("disabled"));

        cut.Find("[data-hit-step=previous]").Click();

        Assert.Equal(((ulong?)TraceEventNumbering.SeqOf(90, 0), (ulong?)90, (int?)0), (focus.HitSeq, focus.TickSeq, focus.StatementId));
        cut.WaitForAssertion(
            () =>
            {
                var pane = cut.Find("[data-pane-content=Values]");
                Assert.Equal(("90", "9001"), (pane.GetAttribute("data-tick"), pane.GetAttribute("data-focus-hit")));
                Assert.Equal("a", cut.Find("[data-var-expr='x'] .var-summary").TextContent);
                Assert.True(cut.Find("[data-hit-step=previous]").HasAttribute("disabled"));
                Assert.False(cut.Find("[data-hit-step=next]").HasAttribute("disabled"));
            },
            UnitTimeouts.Hang);

        cut.Find("[data-hit-step=next]").Click();

        Assert.Equal(((ulong?)TraceEventNumbering.SeqOf(100, 0), (ulong?)100, (int?)0), (focus.HitSeq, focus.TickSeq, focus.StatementId));
        cut.WaitForAssertion(() => Assert.Equal("b", cut.Find("[data-var-expr='x'] .var-summary").TextContent), UnitTimeouts.Hang);
    }

    private static VariableNode Value(string summary) => new("x", "System.Int32", summary, VariableKind.Primitive, []);

    private static TraceHitEntry HitOf(int statementId, string summary) => new(Guid.Empty, statementId, ThreadId: 1, DateTimeOffset.UnixEpoch, [Value(summary)]);

    /// <summary>The state with an opened Recording that has 1 statement and a recorded value at tick 100 (the run is treated as ended).</summary>
    private static OpenedRecordingState OpenedRecording()
    {
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectStableKey: "src/App",
            files: [InstrumentationMapFactory.File("Worker.cs")],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, startLine: 4)]);
        var run = new RunState(RunId, new RunSummary(4242, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.MarkTerminated();
        run.AdvanceTick(100, DateTimeOffset.UnixEpoch);
        var project = run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        project.RecordLatestValue(
            0,
            new RecordedTraceValue(100, new TraceHitEntry(BuildId, 0, ThreadId: 1, DateTimeOffset.UnixEpoch, [new VariableNode("x", "System.Int32", "1", VariableKind.Primitive, [])])));

        var summary = new RecordingSummary(
            RecordingId,
            DateTimeOffset.UnixEpoch,
            null,
            [new RecordingRunSummary(RunId, 4242, "App.exe", DateTimeOffset.UnixEpoch, null, [new RecordingProjectSummary("App", "src/App", BuildId, 1, 100, BuildSnapshotSource.Complete, BuildSnapshotReason: null)], [], [])]);

        return new OpenedRecordingState(summary, [run], new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>>(), new StubRecordingHistorySource());
    }

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus)
    {
        var context = new BunitContext();
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton(TimeProvider.System);
        context.Services.AddSingleton<RealtimeDebugger.UI.Operations.ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }
}
