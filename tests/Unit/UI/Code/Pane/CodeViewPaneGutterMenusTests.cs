using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using Bunit;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Components.Operations;
using static RealtimeDebugger.Tests.Unit.UI.Code.Pane.CodeViewPaneGutterHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Code.Pane;

/// <summary>Right-click in Code (unit tests): a statement and a gutter mark (a placed value recording / wait) each open the menu of their target at the clicked point.</summary>
public sealed class CodeViewPaneGutterMenusTests
{
    /// <summary>
    /// Right-click on a statement focuses the statement and opens the operation menu of the statement at the clicked point (the same menu as `⋯` of an Observation Set Row, only without `Show in Code`).
    /// The statement segment has the target mark (data-op-target) (the sign for suppressing the browser's menu). Not opened in Recording (intent cannot be requested).
    /// </summary>
    [Fact]
    public void RightClickOnAStatement_ShouldSelectIt_AndOpenTheStatementMenu_WithoutShowInCode()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        var row = Row("src/App", 1, "claims");
        store.ObservationConfiguration = StateOf(Default(row));
        var cut = context.Render<CodeViewPane>();
        var surface = context.Render<OperationSurfacePane>();

        var statement = cut.Find("[data-stmt-id='1']");
        Assert.Equal("statement", statement.GetAttribute("data-op-target"));
        statement.ContextMenu(new Microsoft.AspNetCore.Components.Web.MouseEventArgs { ClientX = 300, ClientY = 60 });

        Assert.Equal(1, focus.StatementId);
        Assert.Contains("left: 300px", surface.Find("[data-operation-menu]").GetAttribute("style"));
        var operations = surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")).ToList();
        Assert.DoesNotContain("showInCode", operations);
        Assert.Equal("filterTraceLogHere", operations[0]);
        Assert.Contains("removeTracepoint", operations);
        Assert.DoesNotContain("addTracepoint", operations);
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    /// <summary>
    /// Right-click on a gutter mark (a placed value recording / wait) focuses the statement and opens the menu of that target (1 section, without a heading) at the clicked point.
    /// A mark has the target mark (data-op-target), and an empty slot does not (a right-click does not open a menu).
    /// </summary>
    [Fact]
    public void RightClickOnAGutterMark_ShouldOpenThatTargetsMenu_AndNotOnAnEmptySlot()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        // The gutter projection produces the marks (an on value recording after the judgment report arrives, an off one from intent alone). Here it is checked with an off value recording, whose mark appears from intent alone.
        store.ObservationConfiguration = StateOf(Default(Row("src/App", 0, "claims") with { Trace = TraceIntent.Of("claims") with { Enabled = false } }));
        var cut = context.Render<CodeViewPane>();
        var surface = context.Render<OperationSurfacePane>();
        var t = cut.Find("[data-line='1'] [data-gutter='T']");
        Assert.Equal("tracepoint", t.GetAttribute("data-op-target"));
        Assert.Null(cut.Find("[data-line='1'] [data-gutter='W']").GetAttribute("data-op-target"));

        cut.Find("[data-line='1'] [data-gutter='W']").ContextMenu();
        Assert.Empty(surface.FindAll("[data-operation-menu]"));

        t.ContextMenu(new Microsoft.AspNetCore.Components.Web.MouseEventArgs { ClientX = 12, ClientY = 34 });
        Assert.Equal(0, focus.StatementId);
        Assert.Contains("left: 12px", surface.Find("[data-operation-menu]").GetAttribute("style"));
        Assert.Equal(
            ["watch", "skipLocals", "turnTracepointOn", "removeTracepoint"],
            surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        Assert.Empty(surface.FindAll("[data-operation-section-heading]"));
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    /// <summary>
    /// A click on `no watch` at the right of the line opens the popover for choosing expressions of that statement (the same as `Watch…`) near the clicked point (the Focus does not change). The hover says that a click lets you choose expressions.
    /// An expression typed in the popover is added to the row of that statement.
    /// </summary>
    [Fact]
    public void ClickOnNoWatch_ShouldOpenTheWatchPopoverForThatStatement()
    {
        using var context = CreateContext(out var requests, out var focus, out _, configure: builder => builder
            .WithLatestHit(0, [new VariableNode("claims", "System.String", "\"a\"", VariableKind.String, [])], []));
        var cut = context.Render<CodeViewPane>();
        var surface = context.Render<OperationSurfacePane>();

        var noWatch = cut.Find("[data-line='1'] [data-no-watch]");
        Assert.Equal("No watch expressions on this statement\nClick to choose some", noWatch.GetAttribute("title"));
        noWatch.Click(new Microsoft.AspNetCore.Components.Web.MouseEventArgs { ClientX = 400, ClientY = 20 });

        Assert.Null(focus.StatementId);
        Assert.Contains("left: 400px", surface.Find("[data-watch-popover]").GetAttribute("style"));
        surface.Find("[data-watch-input]").Input("claims.Length");
        surface.Find("[data-watch-input]").KeyDown("Enter");
        cut.WaitForAssertion(
            () =>
            {
                var call = Assert.Single(requests.ObservationConfigurationCalls);
                Assert.Equal(("src/App", (int?)0, true), (call.ProjectStableKey, call.StatementId, call.Row!.IsTracing));
                Assert.Equal(["claims.Length"], call.Row.Expressions);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>When intent cannot be requested (a project without a key), `no watch` is only text and not clickable (no hover either).</summary>
    [Fact]
    public void NoWatch_ShouldNotBeClickable_WithoutAProjectKey()
    {
        using var context = CreateContext(out _, out _, out _, projectStableKey: string.Empty, configure: builder => builder
            .WithLatestHit(0, [new VariableNode("claims", "System.String", "\"a\"", VariableKind.String, [])], []));
        var cut = context.Render<CodeViewPane>();
        var surface = context.Render<OperationSurfacePane>();

        var noWatch = cut.Find("[data-line='1'] [data-no-watch]");
        Assert.Null(noWatch.GetAttribute("title"));
        Assert.Throws<Bunit.MissingEventHandlerException>(() => noWatch.Click());
        Assert.Empty(surface.FindAll(".popover-card"));
    }

    /// <summary>
    /// Right-click on one value at the right of the line opens the menu of that value (the Focus does not change). What is copied is the full text before shortening.
    /// The right of the line has only expression values, and an expression value has `Add to watch` (if the statement does not have it yet). The group mark and `…` are not targets.
    /// </summary>
    [Fact]
    public void RightClickOnAnInlineValue_ShouldOpenTheValueMenu()
    {
        const string longText = "\"a very long text that the inline value cuts short before the end\"";
        using var context = CreateContext(out var requests, out var focus, out var store, configure: builder => builder
            .WithLatestHit(0, [new VariableNode("claims", "System.String", "\"a\"", VariableKind.String, [])], [new VariableNode("user.Name", "System.String", longText, VariableKind.String, [])]));
        var cut = context.Render<CodeViewPane>();
        var surface = context.Render<OperationSurfacePane>();

        var value = Assert.Single(cut.FindAll("[data-line='1'] .inline-value"));
        Assert.Equal("value", value.GetAttribute("data-op-target"));
        Assert.Null(cut.Find("[data-line='1'] .inline-group").GetAttribute("data-op-target"));

        value.ContextMenu();
        Assert.Null(focus.StatementId);
        Assert.Equal(["addValueToWatch", "copyValue", "copyValueExpression"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find("[data-operation=copyValue]").Click();
        Assert.Equal(longText, Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]).Arguments[0]);

        cut.Find("[data-line='1'] .inline-value").ContextMenu();
        Assert.Equal(["addValueToWatch", "copyValue", "copyValueExpression"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find("[data-operation=addValueToWatch]").Click();
        cut.WaitForAssertion(
            () =>
            {
                var call = Assert.Single(requests.ObservationConfigurationCalls);
                Assert.Equal(("src/App", (int?)0), (call.ProjectStableKey, call.StatementId));
                Assert.Equal(["user.Name"], call.Row!.Expressions);
            },
            UnitTimeouts.Hang);
    }
}
