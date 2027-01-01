using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Problems;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using static RealtimeDebugger.Tests.Fixtures.UI.StubDebuggerRequests;
using static RealtimeDebugger.Tests.Unit.UI.Operations.OperationSurfacePaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Operations;

/// <summary>
/// Rendering and execution of the menus of facts (values, trace events) (unit tests): `Add to watch`, `Copy value`, `Copy expression` of a value; `Copy row` and the statement section of a trace event; the heading marks.
/// <c>FactOperationsTests</c> covers the conditions of the items themselves.
/// </summary>
public sealed class OperationSurfacePaneFactsTests
{
    private static readonly ValueOperationTarget OrderTotal = new(Target, "order.Total", "9.50m", ValueOrigin.WatchExpression, CanWatch: true);

    /// <summary>The menu of a value has 1 section (without a heading). `Copy value` copies the full text of the value, and `Copy expression` the full text of the expression.</summary>
    [Fact]
    public void ValueMenu_ShouldCopyTheFullValueAndExpression()
    {
        using var context = CreateContext(out _, out var operations, out _);
        var cut = context.Render<OperationSurfacePane>();
        var target = new ValueOperationTarget(Target, "((Game.Laser)weapons[0]).Heat", "{Heat 12.5 of 100}", ValueOrigin.Local, CanWatch: true);

        OpenOn(cut, operations, target);
        Assert.Equal(["Add to watch", "Copy value", "Copy expression"], cut.FindAll("[data-operation]").Select(item => item.TextContent.Trim()));
        Assert.Empty(cut.FindAll("[data-operation-section-heading]"));
        Assert.Equal("value", cut.Find("[data-operation-section]").GetAttribute("data-operation-section"));
        cut.Find("[data-operation=copyValue]").Click();

        OpenOn(cut, operations, target);
        cut.Find("[data-operation=copyValueExpression]").Click();

        Assert.Equal(
            ["{Heat 12.5 of 100}", "((Game.Laser)weapons[0]).Heat"],
            context.JSInterop.Invocations["navigator.clipboard.writeText"].Select(call => call.Arguments[0]));
        Assert.Empty(cut.FindAll("[data-operation-menu]"));
    }

    /// <summary>`Add to watch` adds the expression to the row, in the current set, of the statement that recorded the value (if there is no row, it creates the recording and the expression in one operation).</summary>
    [Fact]
    public void AddToWatch_ShouldAddTheExpressionToTheCurrentSetRow()
    {
        using var context = CreateContext(out var requests, out var operations, out _);
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, OrderTotal);
        cut.Find("[data-operation=addValueToWatch]").Click();

        cut.WaitForAssertion(
            () =>
            {
                var call = Assert.Single(requests.ObservationConfigurationCalls);
                Assert.Equal((ObservationConfigurationOperation.UpdateRow, ObservationSet.DefaultId, ProjectKey, (int?)0), (call.Operation, call.SetId, call.ProjectStableKey, call.StatementId));
                Assert.True(call.Row!.IsTracing);
                Assert.Equal(["order.Total"], call.Row.Expressions);
            },
            UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll("[data-operation-menu]"));
    }

    /// <summary>If the request of `Add to watch` did not get through, it becomes a problem of the pane that opened the menu (here, Trace Log). No popover is left.</summary>
    [Fact]
    public void AddToWatch_ShouldGiveTheFailureToTheOpeningPane_WhenTheRequestThrows()
    {
        using var context = CreateContext(out var requests, out var operations, out _);
        var problems = context.Services.GetRequiredService<RequestProblems>();
        requests.ObservationConfigurationHandler = _ => Task.FromException<ObservationConfigurationAcceptance>(new InvalidOperationException("boom"));
        var cut = context.Render<OperationSurfacePane>();

        cut.InvokeAsync(() => operations.OpenMenu(OrderTotal, RequestOrigin.TraceLog, 120, 40));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-operation-menu]")), UnitTimeouts.Hang);
        cut.Find("[data-operation=addValueToWatch]").Click();

        cut.WaitForAssertion(() => Assert.Equal(RequestProblem.RequestFailed, problems.Of(RequestOrigin.TraceLog)), UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll(".popover-card"));
    }

    /// <summary>For `Add to watch`, if the same expression has come to exist after the menu was opened, no request is made and it becomes a problem of the pane that opened the menu (the expression already exists).</summary>
    [Fact]
    public void AddToWatch_ShouldGiveTheDuplicateToTheOpeningPane_WithoutRequesting()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        var problems = context.Services.GetRequiredService<RequestProblems>();
        var cut = context.Render<OperationSurfacePane>();

        cut.InvokeAsync(() => operations.OpenMenu(OrderTotal, RequestOrigin.Code, 120, 40));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-operation=addValueToWatch]")), UnitTimeouts.Hang);
        Place(store, requests, Row(ProjectKey, 0, "order.Total"));
        cut.Find("[data-operation=addValueToWatch]").Click();

        cut.WaitForAssertion(() => Assert.Equal(RequestProblem.WatchExpressionDuplicate, problems.Of(RequestOrigin.Code)), UnitTimeouts.Hang);
        Assert.Empty(requests.ObservationConfigurationCalls);
        Assert.Empty(cut.FindAll(".popover-card"));
    }

    /// <summary>
    /// For `Add to watch`, if the root expression has disappeared from the row after the menu was opened (the expression is no longer in a form that may be saved), no request is made and it becomes a problem of the pane that opened the menu.
    /// </summary>
    [Fact]
    public void AddToWatch_ShouldRefuseAnExpressionNoLongerSafeToSave_WithoutRequesting()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        var problems = context.Services.GetRequiredService<RequestProblems>();
        var cut = context.Render<OperationSurfacePane>();
        Place(store, requests, Row(ProjectKey, 0, "this.GetOrders()"));

        cut.InvokeAsync(() => operations.OpenMenu(OrderTotal with { Expression = "this.GetOrders()[0].Name" }, RequestOrigin.Code, 120, 40));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-operation=addValueToWatch]")), UnitTimeouts.Hang);
        Place(store, requests, Row(ProjectKey, 0, "count"));
        var before = requests.ObservationConfigurationCalls.Count;
        cut.Find("[data-operation=addValueToWatch]").Click();

        cut.WaitForAssertion(() => Assert.Equal(RequestProblem.WatchExpressionNotSavable, problems.Of(RequestOrigin.Code)), UnitTimeouts.Hang);
        Assert.Equal(before, requests.ObservationConfigurationCalls.Count);
        Assert.Empty(cut.FindAll(".popover-card"));
    }

    /// <summary>While a Recording is open, the intent cannot be requested, so `Add to watch` is not shown (copy is shown).</summary>
    [Fact]
    public void ValueMenu_ShouldNotOfferAddToWatch_WhileARecordingIsOpen()
    {
        using var context = CreateContext(out _, out var operations, out _);
        context.Services.GetRequiredService<FocusState>().EnterRecording("rec-1", RunId, BuildId, fileIndex: 3, null, null, tickSeq: null);
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, OrderTotal);

        Assert.Equal(["copyValue", "copyValueExpression"], cut.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
    }

    /// <summary>
    /// The menu of a trace event: after the trace event section (the name of the row kind without a mark, `Copy row`), the sections of the statement menu (opened from Trace Log, so `Show in Code` also appears).
    /// `Copy row` copies the text of the row as is.
    /// </summary>
    [Fact]
    public void EventMenu_ShouldLeadWithTheEventSection_ThenTheStatementMenu()
    {
        using var context = CreateContext(out _, out var operations, out _);
        var cut = context.Render<OperationSurfacePane>();
        var hit = new EventOperationTarget(Target, EventOperationKind.Hit, "12:00:00.000\t40\tProgram.cs:12\tn=3");

        cut.InvokeAsync(() => operations.OpenMenu(hit, RequestOrigin.TraceLog, 120, 40));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-operation-menu]")), UnitTimeouts.Hang);

        Assert.Equal(["hit", "statement"], cut.FindAll("[data-operation-section]").Select(section => section.GetAttribute("data-operation-section")));
        Assert.Equal(["Hit", "Program.cs:12"], cut.FindAll("[data-operation-section-heading]").Select(heading => heading.TextContent.Trim()));
        Assert.Empty(cut.FindAll("[data-operation-section=hit] [data-operation-section-heading] [data-mark]"));
        Assert.Equal(["copyRow"], cut.FindAll("[data-operation-section=hit] [data-operation]").Select(item => item.GetAttribute("data-operation")));
        Assert.Equal("showInCode", cut.Find("[data-operation-section=statement] [data-operation]").GetAttribute("data-operation"));

        cut.Find("[data-operation=copyRow]").Click();
        Assert.Equal("12:00:00.000\t40\tProgram.cs:12\tn=3", Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]).Arguments[0]);
    }

    /// <summary>The heading of a wait trace event also has no mark (only what is configured has a mark). If the intent cannot be requested (a project without a key), the statement sections are not shown, and with 1 section there is no heading either.</summary>
    [Fact]
    public void EventMenu_ShouldNotMarkAWait_AndDropTheStatementSections_WithoutAKey()
    {
        using var context = CreateContext(out _, out var operations, out _);
        var cut = context.Render<OperationSurfacePane>();

        cut.InvokeAsync(() => operations.OpenMenu(new EventOperationTarget(Target, EventOperationKind.Wait, "row"), RequestOrigin.TraceLog, 120, 40));
        cut.WaitForAssertion(() => Assert.Equal("Wait", cut.Find("[data-operation-section=wait] [data-operation-section-heading]").TextContent.Trim()), UnitTimeouts.Hang);
        cut.Find(".popover-catcher").Click();

        cut.InvokeAsync(() => operations.OpenMenu(new EventOperationTarget(null, EventOperationKind.Wait, "row"), RequestOrigin.TraceLog, 120, 40));
        cut.WaitForAssertion(() => Assert.Equal(["copyRow"], cut.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation"))), UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll("[data-operation-section-heading]"));
    }

    /// <summary>The value heading has the expression mark for an evaluation result of an expression, and no mark for a variable of Locals (in the menu of an expression row of the current set, when there are 2 sections).</summary>
    [Fact]
    public void ValueHeading_ShouldCarryTheExpressionMark_OnlyForAWatchExpressionValue()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        Place(store, requests, Row(ProjectKey, 0, "order.Total"));
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, OrderTotal with { IsSetExpression = true });

        Assert.Equal(["Watch expression", "Value"], cut.FindAll("[data-operation-section-heading]").Select(heading => heading.TextContent.Trim()));
        Assert.NotNull(cut.Find("[data-operation-section=value] [data-operation-section-heading] [data-mark=expression]"));
        Assert.Equal(["copyValue"], cut.FindAll("[data-operation-section=value] [data-operation]").Select(item => item.GetAttribute("data-operation")));
    }
}
