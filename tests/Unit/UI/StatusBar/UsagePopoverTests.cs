using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.Usage;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.StatusBar;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;
using RealtimeDebugger.UI.Text;
using static RealtimeDebugger.Tests.Unit.UI.StatusBar.UsageProjectionTests;

namespace RealtimeDebugger.Tests.Unit.UI.StatusBar;

/// <summary>The usage item of the status bar, and the breakdown popover that opens when it is clicked (bUnit). For how the numbers are made, see <see cref="UsageProjectionTests"/>.</summary>
public sealed class UsagePopoverTests
{
    /// <summary>The item is always just left of `loss`, and when usage arrives it has the %, the name, and the level of the highest amount in its attributes. `back` is added only while memory shortens it.</summary>
    [Fact]
    public void UsageItem_ShouldSitLeftOfLoss_AndCarryTheHighestAmount()
    {
        using var context = CreateContext(out var store, out _, out _);
        var run = Run();
        store.Add(run);
        var cut = context.Render<StatusBarPane>();

        var item = cut.Find("[data-status=usage]");
        Assert.Equal(("none", null, null), (item.GetAttribute("data-usage-level"), item.GetAttribute("data-usage-kind"), item.GetAttribute("data-usage-percent")));
        Assert.Equal("loss", item.NextElementSibling!.GetAttribute("data-status"));

        var seekBack = new SeekBackUsage("src/App", run.Projects.Single().BuildId, 200, 300, SeekBackShortenedBy.Memory, new UsageAmount(64, 64));
        run.ApplyUsage(Usage(hits: 492, bytes: 1_200, seekBack: [seekBack]), DateTimeOffset.UnixEpoch);
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, run.RunId));

        cut.WaitForAssertion(
            () =>
            {
                var shown = cut.Find("[data-status=usage]");
                Assert.Equal(("over", "data", "120"), (shown.GetAttribute("data-usage-level"), shown.GetAttribute("data-usage-kind"), shown.GetAttribute("data-usage-percent")));
                Assert.Equal("200", cut.Find("[data-status=usageBack]").GetAttribute("data-back-seconds"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>Clicking opens a popover without a backdrop nearby (one block per run, 4 groups), and Esc or a click outside closes it.</summary>
    [Fact]
    public void Clicking_ShouldOpenThePopover_AndEscOrOutsideClickClosesIt()
    {
        using var context = CreateContext(out var store, out _, out _);
        var run = Run();
        run.ApplyUsage(Usage(hits: 492, bytes: 840, thread: new ThreadCaptureUsage(7, 1_230_000, 3_000_000)), DateTimeOffset.UnixEpoch);
        store.Add(run);
        var cut = context.Render<StatusBarPane>();
        Assert.Empty(cut.FindAll("[data-usage-popover]"));

        cut.Find("[data-status=usage]").Click(new MouseEventArgs { ClientX = 300, ClientY = 700 });

        var popover = cut.Find("[data-usage-popover]");
        Assert.Equal(run.RunId.ToString(), popover.QuerySelector("[data-usage-run]")!.GetAttribute("data-usage-run"));
        Assert.Equal(
            [("hits", "12", "normal"), ("data", "84", "warning")],
            popover.QuerySelectorAll("[data-usage-meter]").Select(meter => (meter.GetAttribute("data-usage-meter"), meter.GetAttribute("data-usage-percent"), meter.GetAttribute("data-usage-level"))));
        Assert.Equal(("7", "41"), (popover.QuerySelector("[data-usage-thread]")!.GetAttribute("data-usage-thread"), popover.QuerySelector("[data-usage-thread]")!.GetAttribute("data-usage-percent")));

        popover.KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll("[data-usage-popover]"));

        cut.Find("[data-status=usage]").Click(new MouseEventArgs { ClientX = 300, ClientY = 700 });
        cut.Find(".popover-catcher").Click();
        Assert.Empty(cut.FindAll("[data-usage-popover]"));
    }

    /// <summary>
    /// Clicking the row of a heavy Tracepoint moves the Focus to its statement, and the popover stays open. `▸` opens the breakdown (expressions → Locals).
    /// A right click closes the popover and shows the menu of the statement. The row of a statement not in the Map has no destination to jump to.
    /// </summary>
    [Fact]
    public void TracepointRow_ShouldMoveFocus_KeepThePopoverOpen_AndOpenTheStatementMenuOnRightClick()
    {
        using var context = CreateContext(out var store, out var focus, out var operations);
        var run = new UiProjectStateBuilder()
            .WithFile("Order.cs")
            .WithMethod(fileIndex: 0, "Shop.Order.Place(int)", statementId: 0)
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .WithStatement(fileIndex: 0, startLine: 42, endLine: 42)
            .Build();
        var buildId = run.Projects.Single().BuildId;
        run.ApplyUsage(
            Usage(statements: [Statement(buildId, 1, bytes: 7_100, localsBytes: 400, hits: 120, new WatchExpressionUsage("History", 6_700)), Statement(buildId, 99, bytes: 100, localsBytes: 100, hits: 1)]),
            DateTimeOffset.UnixEpoch);
        store.Add(run);
        var cut = context.Render<StatusBarPane>();
        cut.Find("[data-status=usage]").Click(new MouseEventArgs { ClientX = 300, ClientY = 700 });

        Assert.Equal(["true", "false"], cut.FindAll("[data-usage-statement]").Select(row => row.GetAttribute("data-jumpable")));
        cut.Find("[data-usage-statement][data-stmt-id='1']").Click();

        Assert.Equal((run.RunId, buildId, 0, 1), (focus.RunId!.Value, focus.BuildId!.Value, focus.FileIndex!.Value, focus.StatementId!.Value));
        Assert.NotEmpty(cut.FindAll("[data-usage-popover]"));

        cut.Find("[data-usage-statement][data-stmt-id='1'] [data-row-action=expand]").Click();
        Assert.Equal(
            [("History", "94"), ("locals", "6")],
            cut.FindAll("[data-usage-share]").Select(share => (share.GetAttribute("data-usage-share"), share.GetAttribute("data-usage-percent"))));
        Assert.Equal(1, focus.StatementId);

        cut.Find("[data-usage-statement][data-stmt-id='1']").ContextMenu(new MouseEventArgs { ClientX = 320, ClientY = 640 });

        Assert.Empty(cut.FindAll("[data-usage-popover]"));
        Assert.IsType<MenuSurface>(operations.Surface);
    }

    private static RunState Run() => new UiProjectStateBuilder().WithFile("A.cs").Build();

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus, out ObjectOperations operations)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        operations = context.Services.GetRequiredService<ObjectOperations>();
        return context;
    }
}
