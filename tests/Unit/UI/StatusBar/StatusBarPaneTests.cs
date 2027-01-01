using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using static RealtimeDebugger.Tests.Unit.UI.Support.UiProjectStateBuilder;
using RealtimeDebugger.UI.Components.StatusBar;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.Tests.Unit.UI.StatusBar;

/// <summary>Locks in the status bar with a stub store and the real renderer (bUnit). The rules of the totals belong to <c>StatusBarProjectionTests</c>.</summary>
public sealed class StatusBarPaneTests
{
    [Fact]
    public void StatusBar_ShouldFollowStoreAndFocus_AndJumpToHeldOnClick()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2)
            .AtTick(7)
            .Build();
        var project = run.Projects.Single();
        store.Add(run);
        var cut = context.Render<StatusBarPane>();

        var bar = cut.Find("[data-pane-content=Status]");
        Assert.Equal("1", bar.GetAttribute("data-running-runs"));
        Assert.Equal("0", bar.GetAttribute("data-held-infinite"));
        Assert.True(cut.Find("[data-status=held]").HasAttribute("disabled"));
        Assert.Equal("0", bar.GetAttribute("data-held-finite"));
        Assert.Equal([("infinite", "0")], cut.FindAll("[data-status=held] [data-held-mark]").Select(mark => (mark.GetAttribute("data-held-mark"), mark.GetAttribute("data-held-threads"))));

        focus.SelectFile(run.RunId, project.BuildId, fileIndex: 0);
        cut.WaitForAssertion(() => Assert.Equal("Worker.cs", cut.Find(".status-focus").GetAttribute("data-focus-file")), UnitTimeouts.Hang);

        project.ApplyHeld(new Dictionary<int, HeldStatement> { [1] = new(1, [new HeldThread(3, 0, DateTimeOffset.UnixEpoch, LimitMs: null, StartSeq: 1)], DateTimeOffset.UnixEpoch) });
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, run.RunId));
        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find("[data-pane-content=Status]").GetAttribute("data-held-infinite")), UnitTimeouts.Hang);

        cut.Find("[data-status=held]").Click();

        Assert.Equal(1, focus.StatementId);
        Assert.Equal(run.RunId, focus.RunId);
        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find(".status-focus").GetAttribute("data-focus-stmt")), UnitTimeouts.Hang);
    }

    /// <summary>
    /// The held marks of the status bar show infinite and finite apart (the text `held` is not shown). Infinite is always shown (even 0), finite only while there are any.
    /// Clicking visits only statements held infinitely; if there are only statements waiting finitely, infinite is 0 and it cannot be clicked.
    /// </summary>
    [Fact]
    public void StatusBar_ShouldShowBothKindsApart_AndVisitOnlyInfinitelyHeldStatements()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2)
            .AtTick(7)
            .WithHeldLimits(statementId: 0, 500)
            .Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, fileIndex: 0);
        var cut = context.Render<StatusBarPane>();

        var bar = cut.Find("[data-pane-content=Status]");
        Assert.Equal(("0", "1"), (bar.GetAttribute("data-held-infinite"), bar.GetAttribute("data-held-finite")));
        Assert.True(cut.Find("[data-status=held]").HasAttribute("disabled"));
        Assert.Equal(
            [("infinite", "0", "#rtd-mark-wait-infinite"), ("finite", "1", "#rtd-mark-wait-finite")],
            cut.FindAll("[data-status=held] [data-held-mark]").Select(mark => (mark.GetAttribute("data-held-mark"), mark.GetAttribute("data-held-threads"), mark.QuerySelector("use")!.GetAttribute("href"))));

        run.Projects.Single().ApplyHeld(new Dictionary<int, HeldStatement>
        {
            [0] = new(0, [new HeldThread(1, 0, DateTimeOffset.UnixEpoch, LimitMs: 500, StartSeq: 1)], DateTimeOffset.UnixEpoch),
            [1] = new(
                1,
                [
                    new HeldThread(2, 0, DateTimeOffset.UnixEpoch, LimitMs: null, StartSeq: 2),
                    new HeldThread(3, 0, DateTimeOffset.UnixEpoch, LimitMs: null, StartSeq: 3),
                    new HeldThread(4, 0, DateTimeOffset.UnixEpoch, LimitMs: null, StartSeq: 4),
                ],
                DateTimeOffset.UnixEpoch),
        });
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, run.RunId));
        cut.WaitForAssertion(() => Assert.Equal("3", cut.Find("[data-pane-content=Status]").GetAttribute("data-held-infinite")), UnitTimeouts.Hang);

        var marks = cut.FindAll("[data-status=held] [data-held-mark]");
        Assert.Equal([("infinite", "3"), ("finite", "1")], marks.Select(mark => (mark.GetAttribute("data-held-mark"), mark.GetAttribute("data-held-threads"))));
        Assert.DoesNotContain("held", cut.Find("[data-status=held]").TextContent);

        cut.Find("[data-status=held]").Click();
        Assert.Equal(1, focus.StatementId);
        cut.Find("[data-status=held]").Click();
        Assert.Equal(1, focus.StatementId);

        // The held count is the present of the whole debugger: clicking it from a pinned tick returns to the latest together with the jump to the statement (if it stayed pinned, there would be no mark at the destination).
        var buildId = run.Projects.Single().BuildId;
        focus.SelectFile(run.RunId, buildId, fileIndex: 0);
        focus.SeekTo(3);
        cut.Find("[data-status=held]").Click();
        Assert.Equal((FocusMode.Live, (ulong?)null, (int?)1), (focus.Mode, focus.TickSeq, focus.StatementId));

        // Clicking it while viewing a Recording returns the read source to LIVE too.
        focus.EnterRecording("rec-1", run.RunId, buildId, fileIndex: 0, methodIndex: null, statementId: null, tickSeq: 3);
        cut.Find("[data-status=held]").Click();
        Assert.Equal((FocusMode.Live, (string?)null, (ulong?)null, (int?)1), (focus.Mode, focus.RecordingId, focus.TickSeq, focus.StatementId));
    }

    /// <summary>The read source and the position in time are shown only in the toolbar (the same state is not shown in two places). Even when pinned, neither LIVE nor the text of the tick appears in the status bar.</summary>
    [Fact]
    public void StatusBar_ShouldNotRepeatTheSourceOrTheTimePosition()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder().WithFile("Worker.cs").AtTick(7).Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, fileIndex: 0);
        var cut = context.Render<StatusBarPane>();

        focus.SeekTo(5);

        Assert.True(focus.IsPinned);
        cut.Render();
        Assert.Empty(cut.FindAll("[data-status=mode], [data-status=time]"));
        Assert.DoesNotContain("LIVE", cut.Find("[data-pane-content=Status]").TextContent);
        Assert.DoesNotContain("◆ tick", cut.Find("[data-pane-content=Status]").TextContent);
    }

    /// <summary>Shows the current set by name (even with no run selected; ◉ is not added). Changes when the current set changes (a fact of configuration).</summary>
    [Fact]
    public void StatusBar_ShouldShowTheCurrentSetByName_EvenWithoutARun()
    {
        using var context = CreateContext(out var store, out _);
        var sets = new[] { ObservationSet.Empty("probe") with { Name = "Checkout probe" } };
        store.ObservationConfiguration = ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(1, AcceptedObservationConfiguration.FromSets(sets)));
        var cut = context.Render<StatusBarPane>();

        var set = cut.Find("[data-status=set]");
        Assert.Equal(("default", "set: default"), (set.GetAttribute("data-current-set"), set.TextContent));
        Assert.DoesNotContain("◉", cut.Markup);

        store.ObservationConfiguration = ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(2, AcceptedObservationConfiguration.FromSets(sets, "probe")));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));

        cut.WaitForAssertion(
            () =>
            {
                var current = cut.Find("[data-status=set]");
                Assert.Equal(("probe", "set: Checkout probe"), (current.GetAttribute("data-current-set"), current.TextContent));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>A statement is told by its line number, and RTD ids (the numbers of statements, nodes, hits) do not appear in the text (kept in the hover and data-*; only one of the node and the hit can be held).</summary>
    [Fact]
    public void StatusBar_ShouldNameTheStatementByItsLine_AndKeepRtdIdsOutOfTheText()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder().WithFile("Worker.cs").WithStatement(fileIndex: 0, startLine: 1, endLine: 1).AtTick(7).Build();
        var buildId = run.Projects.Single().BuildId;
        store.Add(run);
        focus.SelectFile(run.RunId, buildId, fileIndex: 0);
        var cut = context.Render<StatusBarPane>();
        Assert.Empty(cut.FindAll("[data-status=statement]"));
        Assert.Null(cut.Find(".status-focus").GetAttribute("data-focus-node"));
        Assert.Null(cut.Find(".status-focus").GetAttribute("data-focus-hit"));

        focus.SelectHit(run.RunId, buildId, fileIndex: 0, statementId: 0, tickSeq: 5, hitSeq: 2);

        cut.WaitForAssertion(
            () =>
            {
                var statement = cut.Find("[data-status=statement]");
                Assert.Equal(("L1", "statement 0"), (statement.TextContent, statement.GetAttribute("title")));
                var bar = cut.Find(".status-focus");
                Assert.Equal(("0", "2", null), (bar.GetAttribute("data-focus-stmt"), bar.GetAttribute("data-focus-hit"), bar.GetAttribute("data-focus-node")));
                Assert.DoesNotContain("#", bar.TextContent, StringComparison.Ordinal);
            },
            UnitTimeouts.Hang);

        focus.SelectExecutionNode(run.RunId, buildId, fileIndex: 0, methodIndex: null, statementId: 0, nodeId: 12);

        cut.WaitForAssertion(
            () =>
            {
                var bar = cut.Find(".status-focus");
                Assert.Equal(("12", null), (bar.GetAttribute("data-focus-node"), bar.GetAttribute("data-focus-hit")));
                Assert.DoesNotContain("#", bar.TextContent, StringComparison.Ordinal);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>config is the number of configuration problems, and clicking visits the statements in question that are in the Map, in order. notices is the number of effective Notices, and clicking goes to the latest destination. No tab is opened.</summary>
    [Fact]
    public void StatusBar_ShouldCountObservationConfigurationProblemsAndNotices_AndJumpOnClick()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Invalid(1), Unbound(42))
            .Build();
        store.Add(run);
        store.NoticeList.Add(new Notice(1, DateTimeOffset.UnixEpoch, NoticeKind.ObservationConfigurationRejected, null, null, "src/App", 0, "tp", null, 0, "InvalidWait"));
        var cut = context.Render<StatusBarPane>();

        var bar = cut.Find("[data-pane-content=Status]");
        Assert.Equal("2", bar.GetAttribute("data-config-count"));
        Assert.Equal("1", bar.GetAttribute("data-notice-count"));

        cut.Find("[data-status=config]").Click();
        Assert.Equal(1, focus.StatementId);

        cut.Find("[data-status=notices]").Click();
        Assert.Equal(0, focus.StatementId);

        // When another change is accepted and the Revision advances, the Notice disappears from the count, and there is no destination to jump to either.
        store.ObservationConfiguration = ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(1, AcceptedObservationConfiguration.Empty));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
        cut.WaitForAssertion(() => Assert.Equal("0", cut.Find("[data-pane-content=Status]").GetAttribute("data-notice-count")), UnitTimeouts.Hang);
        Assert.True(cut.Find("[data-status=notices]").HasAttribute("disabled"));
    }

    /// <summary>Every count has a hover that says what it counts, also at 0 (when its button cannot be clicked).</summary>
    [Fact]
    public void StatusBar_ShouldExplainEveryCount()
    {
        using var context = CreateContext(out _, out _);
        var cut = context.Render<StatusBarPane>();

        Assert.All(["runs", "config", "held", "loss", "notices"], status => Assert.NotEmpty(cut.Find($"[data-status={status}]").GetAttribute("title")!));
    }

    /// <summary>If old Notices were dropped by the retention limit, the notices item tells it by a count and a hover (whether the dropped ones are effective is unknown, so they are not added to the number).</summary>
    [Fact]
    public void StatusBar_ShouldSayHowManyOldNoticesWereDropped()
    {
        using var context = CreateContext(out var store, out _);
        store.NoticeList.Add(new Notice(4, DateTimeOffset.UnixEpoch, NoticeKind.RegistrationRejected, null, null, null, null, null, null, null, "map unreadable"));
        var cut = context.Render<StatusBarPane>();

        var notices = cut.Find("[data-status=notices]");
        Assert.Equal("3", notices.GetAttribute("data-notices-dropped"));
        Assert.Contains("3 older notice(s) were dropped", notices.GetAttribute("title"));
        Assert.Equal("1", cut.Find("[data-pane-content=Status]").GetAttribute("data-notice-count"));
    }

    /// <summary>Shows a lamp only while rules of the Focus (invisible panes) are failing, and its title tells which rule and points to the log. It disappears when they succeed.</summary>
    [Fact]
    public void StatusBar_ShouldShowFailingPoliciesLamp_UntilTheyRecover()
    {
        using var context = CreateContext(out _, out var focus);
        var cut = context.Render<StatusBarPane>();
        Assert.Empty(cut.FindAll("[data-status=policiesFailed]"));

        focus.ReportPolicyFailed(FocusPolicyKind.FocusUrl);
        focus.ReportPolicyFailed(FocusPolicyKind.RunFollow);

        cut.WaitForAssertion(() => Assert.Equal("runFollow focusUrl", cut.Find("[data-status=policiesFailed]").GetAttribute("data-failing-policies")), UnitTimeouts.Hang);
        var lamp = cut.Find("[data-status=policiesFailed]");
        Assert.Contains("2 rules failing", lamp.TextContent);
        Assert.Contains("Run follow failed", lamp.GetAttribute("title"));
        Assert.Contains("See the log", lamp.GetAttribute("title"));

        focus.ReportPolicySucceeded(FocusPolicyKind.RunFollow);
        focus.ReportPolicySucceeded(FocusPolicyKind.FocusUrl);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-status=policiesFailed]")), UnitTimeouts.Hang);
    }

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus)
    {
        var context = new BunitContext();
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<RealtimeDebugger.UI.Public.IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<RealtimeDebugger.UI.Operations.ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }
}
