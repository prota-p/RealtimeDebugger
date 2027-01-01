using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Components.TraceLog;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>
/// Right-click on Trace Log rows (unit tests): hit and wait rows = the trace event (`Copy row` + the statement menu), one value in a hit row and an expanded value row = the value, a method node = the method.
/// Iteration nodes have no menu. A right-click does not change the Focus.
/// Window: hits of statement 0 (method node 1; expression `order` and variable `x`) and statement 1 (iteration node 2) at tick 100.
/// </summary>
public sealed class TraceLogPaneMenuTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const string HitRow = "[data-row-kind=hit][data-tick='100'][data-stmt-id='0']";

    /// <summary>Right-click on a hit row (the place part too) = the trace event section (`Copy row`) + the statement sections. `Copy row` copies the text of the shown columns separated by tabs. The Focus does not move.</summary>
    [Fact]
    public void HitRow_ShouldOpenTheEventMenu_WithTheStatementSections()
    {
        using var context = CreateContext(out var store, out var focus, out _);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        var surface = context.Render<OperationSurfacePane>();

        Assert.Equal("hit", cut.Find(HitRow).GetAttribute("data-op-target"));
        cut.Find($"{HitRow} [data-row-target=place]").ContextMenu(new MouseEventArgs { ClientX = 60, ClientY = 30 });

        Assert.Equal(["hit", "statement"], surface.FindAll("[data-operation-section]").Select(section => section.GetAttribute("data-operation-section")));
        Assert.Equal(["Hit", "Worker.cs:4"], surface.FindAll("[data-operation-section-heading]").Select(heading => heading.TextContent.Trim()));
        Assert.Contains("showInCode", surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        Assert.Null(focus.StatementId);

        surface.Find("[data-operation=copyRow]").Click();
        var text = (string)Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]).Arguments[0]!;
        Assert.Equal(3, text.Split('\t').Length);
        Assert.EndsWith("\torder={Total=9.5}", text);
    }

    /// <summary>Right-click on one value in a hit row (expression values only; Locals are not in the row) = the menu of that value (not of the trace event). `Add to watch` can add an expression value to that statement in the current set.</summary>
    [Fact]
    public void HitValue_ShouldOpenTheValueMenu_AndAddAnExpressionValue()
    {
        using var context = CreateContext(out var store, out var focus, out var requests);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        var surface = context.Render<OperationSurfacePane>();

        Assert.Empty(cut.FindAll($"{HitRow} .trace-value[data-name='x']"));
        cut.Find($"{HitRow} .trace-value[data-name='order']").ContextMenu();
        Assert.Empty(surface.FindAll("[data-operation-section=hit]"));
        Assert.Equal(["addValueToWatch", "copyValue", "copyValueExpression"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find("[data-operation=addValueToWatch]").Click();

        cut.WaitForAssertion(
            () =>
            {
                var call = Assert.Single(requests.ObservationConfigurationCalls);
                Assert.Equal(("src/App", (int?)0), (call.ProjectStableKey, call.StatementId));
                Assert.Equal(["order"], call.Row!.Expressions);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>
    /// Right-click on an expanded value row = the menu of that value. The expression is the full text from the root (`order.Total`), and adding it puts it in the row of that statement.
    /// Expanding a hit shows only the first level (expressions and the Locals group row), and children open one level at a time with the chevron of the value.
    /// </summary>
    [Fact]
    public void ExpandedValueRow_ShouldOpenTheValueMenu_WithTheFullExpression()
    {
        using var context = CreateContext(out var store, out var focus, out var requests);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find($"{HitRow} [data-row-action=expand]").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".trace-row[data-row-kind=variable]").Count), UnitTimeouts.Hang);
        cut.Find(".trace-row[data-row-kind=variable] [data-row-action=expand-value]").Click();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".trace-row[data-row-kind=variable]").Count), UnitTimeouts.Hang);
        var total = cut.FindAll(".trace-row[data-row-kind=variable]")[1];
        Assert.Equal("value", total.GetAttribute("data-op-target"));
        total.ContextMenu();

        surface.Find("[data-operation=copyValueExpression]").Click();
        Assert.Equal("order.Total", Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]).Arguments[0]);

        cut.FindAll(".trace-row[data-row-kind=variable]")[1].ContextMenu();
        surface.Find("[data-operation=addValueToWatch]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["order.Total"], Assert.Single(requests.ObservationConfigurationCalls).Row!.Expressions), UnitTimeouts.Hang);
    }

    /// <summary>A Locals variable itself in the expanded value tree (a root row) can also be added by `Add to watch` (when that variable is not an expression yet).</summary>
    [Fact]
    public void ExpandedLocalRoot_ShouldOfferAddToWatch()
    {
        using var context = CreateContext(out var store, out var focus, out var requests);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find($"{HitRow} [data-row-action=expand]").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".trace-row[data-row-kind=variable]").Count), UnitTimeouts.Hang);
        cut.Find("[data-row-action=toggle-locals]").Click();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".trace-row[data-row-kind=variable]").Count), UnitTimeouts.Hang);
        var local = cut.FindAll(".trace-row[data-row-kind=variable]")[2];
        Assert.Equal(("1", "x"), (local.GetAttribute("data-depth"), local.QuerySelector(".trace-var-name")!.TextContent));
        local.ContextMenu();
        Assert.Equal(["addValueToWatch", "copyValue", "copyValueExpression"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));

        surface.Find("[data-operation=addValueToWatch]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["x"], Assert.Single(requests.ObservationConfigurationCalls).Row!.Expressions), UnitTimeouts.Hang);
    }

    /// <summary>
    /// The Locals group row: closed at first for a hit with expressions, open for a hit without. A click anywhere on the row, the chevron, and ← / → on the chevron toggle it, and closing and expanding the hit again keeps it.
    /// It is not a value: no menu, and a click does not move the Focus.
    /// </summary>
    [Fact]
    public void LocalsGroup_ShouldToggle_AndReturnToItsInitialStateWhenTheHitIsClosed()
    {
        using var context = CreateContext(out var store, out var focus, out _);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        var surface = context.Render<OperationSurfacePane>();
        const string group = "[data-var-group=locals]";
        const string chevron = "[data-row-action=toggle-locals]";
        void ShouldBe(string expanded, params string[] names) => cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(expanded, cut.Find(chevron).GetAttribute("aria-expanded"));
                Assert.Equal(names, cut.FindAll(".trace-var-name").Select(name => name.TextContent));
            },
            UnitTimeouts.Hang);

        cut.Find($"{HitRow} [data-row-action=expand]").Click();
        ShouldBe("false", "order");
        Assert.Equal("Locals 1", cut.Find(group).TextContent.Trim());
        var row = cut.Find(group).Closest(".trace-row")!;
        Assert.Null(row.GetAttribute("data-op-target"));
        row.ContextMenu();
        Assert.Empty(surface.FindAll("[data-operation-menu]"));

        cut.Find(group).Closest(".trace-row")!.Click();
        ShouldBe("true", "order", "x");
        Assert.Null(focus.StatementId);
        Assert.False(focus.IsPinned);
        cut.Find(chevron).KeyDown("ArrowLeft");
        ShouldBe("false", "order");
        cut.Find(chevron).KeyDown("ArrowRight");
        ShouldBe("true", "order", "x");

        cut.Find($"{HitRow} [data-row-action=expand]").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(group)), UnitTimeouts.Hang);
        cut.Find($"{HitRow} [data-row-action=expand]").Click();
        ShouldBe("false", "order");
        cut.Find($"{HitRow} [data-row-action=expand]").Click();

        // A hit without expressions is opened to read Locals.
        cut.Find("[data-row-kind=hit][data-stmt-id='1'] [data-row-action=expand]").Click();
        ShouldBe("true", "x");
        cut.Find(chevron).Click();
        ShouldBe("false");
    }

    /// <summary>
    /// Clicking `no watch` in a hit row without expressions opens, near the click, the popover to choose the statement's expressions (the Locals of that statement). The hit of the row is not selected (time is not pinned).
    /// A hit row with expressions has no `no watch`. Choosing in the popover adds the expression to the row of that statement.
    /// </summary>
    [Fact]
    public void NoWatch_ShouldOpenTheWatchPopover_WithoutSelectingTheHit()
    {
        using var context = CreateContext(out var store, out var focus, out var requests);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        var surface = context.Render<OperationSurfacePane>();
        const string noWatchRow = "[data-row-kind=hit][data-tick='100'][data-stmt-id='1']";

        Assert.Empty(cut.FindAll($"{HitRow} [data-no-watch]"));
        var noWatch = cut.Find($"{noWatchRow} [data-no-watch]");
        Assert.Equal("No watch expressions on this statement\nClick to choose some", noWatch.GetAttribute("title"));
        noWatch.Click(new MouseEventArgs { ClientX = 70, ClientY = 40 });

        Assert.Contains("left: 70px", surface.Find("[data-watch-popover]").GetAttribute("style"));
        Assert.Null(focus.StatementId);
        Assert.False(focus.IsPinned);
        Assert.Null(cut.Find(noWatchRow).GetAttribute("data-selected"));
        surface.Find("[data-watch-local=x]").Click();
        cut.WaitForAssertion(
            () =>
            {
                var call = Assert.Single(requests.ObservationConfigurationCalls);
                Assert.Equal(("src/App", (int?)1), (call.ProjectStableKey, call.StatementId));
                Assert.Equal(["x"], call.Row!.Expressions);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>Right-click on a method node = the method menu (same as a row of Methods). Iteration nodes have no menu.</summary>
    [Fact]
    public void MethodNode_ShouldOpenTheMethodMenu_ButAnIterationNodeShouldNot()
    {
        using var context = CreateContext(out var store, out var focus, out _);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        var surface = context.Render<OperationSurfacePane>();

        Assert.Null(cut.Find(".trace-row[data-node-id='2']").GetAttribute("data-op-target"));
        cut.Find(".trace-row[data-node-id='2']").ContextMenu();
        Assert.Empty(surface.FindAll("[data-operation-menu]"));

        Assert.Equal("method", cut.Find(".trace-row[data-node-id='1']").GetAttribute("data-op-target"));
        cut.Find(".trace-row[data-node-id='1']").ContextMenu();
        Assert.Equal(["filterTraceLogHere", "copyName"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        Assert.Equal("method", surface.Find("[data-operation-section]").GetAttribute("data-operation-section"));

        surface.Find("[data-operation=copyName]").Click();
        Assert.Equal("Work", Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]).Arguments[0]);
    }

    /// <summary>If a request from a Trace Log menu did not arrive, the notice bar at the top of the Trace Log (above the bar) says so. It disappears when the next request from the Trace Log arrives.</summary>
    [Fact]
    public void MenuRequest_ShouldShowTheFailureInTheTraceLogBand_UntilTheNextRequest()
    {
        using var context = CreateContext(out var store, out var focus, out var requests);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        requests.ObservationConfigurationHandler = _ => Task.FromException<RealtimeDebugger.Observation.Public.ObservationConfiguration.ObservationConfigurationAcceptance>(new InvalidOperationException("boom"));
        var cut = context.Render<TraceLogPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find($"{HitRow} .trace-value[data-name='order']").ContextMenu();
        surface.Find("[data-operation=addValueToWatch]").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.Find("[data-notice='requestFailed']").TextContent), UnitTimeouts.Hang);
        Assert.Equal("notice-bar", cut.Find("[data-pane-content=TraceLog]").FirstElementChild!.ClassName);

        requests.ObservationConfigurationHandler = _ => Task.FromResult(RealtimeDebugger.Observation.Public.ObservationConfiguration.ObservationConfigurationAcceptance.Accepted(2, []));
        cut.Find($"{HitRow} .trace-value[data-name='order']").ContextMenu();
        surface.Find("[data-operation=addValueToWatch]").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-notice]")), UnitTimeouts.Hang);
    }

    private static void Supply(StubObservationState store)
    {
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectStableKey: "src/App",
            files: [InstrumentationMapFactory.File("Worker.cs", methods: [InstrumentationMapFactory.Method("Work", 0)])],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 4),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 8, locals: [new RealtimeDebugger.Protocol.InstrumentationMap.LocalMapping { Name = "x", StaticTypeId = null }]),
            ]);
        var run = new RunState(RunId, new RunSummary(4242, "App.exe", "DEV-01", "App", string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        run.AdvanceTick(101, DateTimeOffset.UnixEpoch.AddSeconds(10));
        store.Add(run);
        store.ExecutionNodes = ExecutionNodeTable.Restore([new ExecutionNodeEntry(BuildId, 1, 0, 0, 1), new ExecutionNodeEntry(BuildId, 2, 1, 1, 1, Iteration: 1)]);
        var order = new VariableNode("order", "Order", "{Order}", VariableKind.Object, [new VariableNode("Total", "System.Decimal", "9.5", VariableKind.Primitive, [])]);
        TraceHitEntry[] hits = [Hit(0, node: 1) with { WatchExpressions = [order] }, Hit(1, node: 2)];
        TraceTickRecord[] records = [new(100, DateTimeOffset.UnixEpoch.AddSeconds(10), TraceEventNumbering.Numbered(100, hits), [])];
        store.TraceTickHistorySource = (_, _, from, to) => new TraceTickHistory(from, to, records, retainedFromTickSeq: 0, latestObservedTickSeq: to);
    }

    private static TraceHitEntry Hit(int statementId, long node) =>
        new(BuildId, statementId, ThreadId: 1, DateTimeOffset.UnixEpoch, [new VariableNode("x", "System.Int32", "1", VariableKind.Primitive, [])], node);

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus, out StubDebuggerRequests requests)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<RealtimeDebugger.UI.Eventing.IBackgroundRunner, InlineBackgroundRunner>();
        context.Services.AddSingleton<TimeProvider>(new RealtimeDebugger.Tests.Fixtures.ManualTimeProvider());
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        requests = (StubDebuggerRequests)context.Services.GetRequiredService<IDebuggerRequests>();
        return context;
    }
}
