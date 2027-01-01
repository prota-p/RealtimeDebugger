using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Fixtures.UI.StubDebuggerRequests;
using static RealtimeDebugger.Tests.Unit.UI.Code.Pane.CodeViewPaneGutterHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Code.Pane;

/// <summary>
/// Clicks on the gutter marks (value recording, wait) of Code (unit tests): click → the Focus change and the input to the Request Adapter, the pending display, and the notice bars for a rejection / the reason a request cannot be made.
/// The store and the Request Adapter are stand-ins, and the loop (acceptance → event → fact) is not run.
/// </summary>
public sealed class CodeViewPaneGutterTests
{
    /// <summary>Only a line where a statement starts has the T / W slots, and they are none without a mark. The basis is HasStatementStart of the projection.</summary>
    [Fact]
    public void Gutter_ShouldRenderEmptySlots_OnlyWhereAStatementStarts()
    {
        var run = Run().Build();
        var line1 = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, lineNumber: 1, selectedStatementId: null);
        var line3 = CodeProjection.BuildLine(Project(run), run.TickSeq, 0, SourceLines, lineNumber: 3, selectedStatementId: null);
        Assert.True(line1.HasStatementStart);
        Assert.False(line3.HasStatementStart);

        using var context = CreateContext(out _, out _, out _);
        var cut = context.Render<CodeViewPane>();

        Assert.Equal(["none", "none"], cut.FindAll("[data-line='1'] [data-gutter]").Select(slot => slot.GetAttribute("data-binding")));
        Assert.Empty(cut.FindAll("[data-line='3'] [data-gutter]"));
    }

    /// <summary>In Recording, the marks of intent (the gutter) are not shown, slots included, and neither are the notice bars about intent (rejection, no key). The marks of facts (heat, selection) are the same.</summary>
    [Fact]
    public void Recording_ShouldHideGutterAndIntentNotices()
    {
        using var context = CreateContext(out _, out var focus, out var store, projectStableKey: string.Empty);
        var run = store.Runs.Single();
        var project = Project(run);
        Assert.False(CodeProjection.BuildLine(project, run.TickSeq, 0, SourceLines, lineNumber: 1, selectedStatementId: null, showIntent: false).HasStatementStart);

        // Put a Recording with the same run / build in the opened state, and move the Focus there.
        var recorded = new RunState(run.RunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        recorded.GetOrAddProject(project.BuildId, () => new RunProjectState(project.BuildId, "App", project.InstrumentationMap, new ProjectSourceSnapshot(string.Empty, @"C:\repo\.rtd\recordings\rec-1\builds\b", [])));
        store.OpenedRecording =new OpenedRecordingState(
            new RealtimeDebugger.Observation.Public.Recording.RecordingSummary("rec-1", DateTimeOffset.UnixEpoch, null, []),
            [recorded],
            new Dictionary<Guid, IReadOnlyList<RealtimeDebugger.Observation.Public.Recording.RecordingProjectSummary>>(),
            new StubRecordingHistorySource());
        var cut = context.Render<CodeViewPane>();
        Assert.NotEmpty(cut.FindAll("[data-gutter]"));
        Assert.NotEmpty(cut.FindAll("[data-notice='projectKeyMissing']"));

        focus.EnterRecording("rec-1", run.RunId, project.BuildId, fileIndex: 0, null, null, tickSeq: null);

        cut.WaitForAssertion(
            () =>
            {
                Assert.NotEmpty(cut.FindAll("[data-line]"));
                Assert.Empty(cut.FindAll("[data-gutter]"));
                Assert.Empty(cut.FindAll(InteractionNotices));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>Click on a T without a mark: focuses the first statement of the line, and requests a row in the default set that records that statement.</summary>
    [Fact]
    public void ClickT_ShouldSelectStatement_AndStartTracingInTheDefaultSet()
    {
        using var context = CreateContext(out var requests, out var focus, out _);
        var cut = context.Render<CodeViewPane>();

        cut.Find("[data-line='2'] [data-gutter='T']").Click();

        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ObservationConfigurationOperation.UpdateRow, ObservationSet.DefaultId, "src/App", (int?)1), (call.Operation, call.SetId, call.ProjectStableKey, call.StatementId));
            Assert.NotNull(call.Row);
            Assert.True(call.Row.IsTracing);
            Assert.Null(call.Row.Wait);
            Assert.Empty(call.Row.Expressions);
        }, UnitTimeouts.Hang);
        Assert.Equal(1, focus.StatementId);
    }

    /// <summary>If another statement on the same line is selected, that statement is the target (the Focus is not moved back to the first one on its own).</summary>
    [Fact]
    public void ClickT_ShouldKeepSelectedStatement_WhenItStartsOnTheLine()
    {
        using var context = CreateContext(out var requests, out var focus, out _);
        focus.SelectStatement(2);
        var cut = context.Render<CodeViewPane>();

        cut.Find("[data-line='2'] [data-gutter='T']").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, Assert.Single(requests.ObservationConfigurationCalls).StatementId), UnitTimeouts.Hang);
        Assert.Equal(2, focus.StatementId);
    }

    /// <summary>W requests a WaitPoint with the initial length (500 ms; finite, so placing one never holds the app until released). An infinite Wait is chosen in the length popover.</summary>
    [Fact]
    public void ClickW_ShouldPutAWaitPointWithTheInitialLength()
    {
        using var context = CreateContext(out var requests, out _, out _);
        var cut = context.Render<CodeViewPane>();

        cut.Find("[data-line='1'] [data-gutter='W']").Click();

        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ObservationConfigurationOperation.UpdateRow, ObservationSet.DefaultId, (int?)0), (call.Operation, call.SetId, call.StatementId));
            Assert.NotNull(call.Row);
            Assert.Equal(((TraceIntent?)null, (TimeSpan?)TimeSpan.FromMilliseconds(500)), (call.Row.Trace, call.Row.Wait));
        }, UnitTimeouts.Hang);
    }

    /// <summary>After W places a wait, the length popover (`∞`, the milliseconds input) is shown near the clicked point. Typing and Enter sets that length and closes the popover.</summary>
    [Fact]
    public void ClickW_ShouldOfferTheWaitLength_AndEnterSetsIt()
    {
        using var context = CreateContext(out var requests, out _, out _);
        var cut = context.Render<CodeViewPane>();
        // The popovers (length, confirm) are shown by the one host in the window.
        var surface = context.Render<OperationSurfacePane>();

        cut.Find("[data-line='1'] [data-gutter='W']").Click(new Microsoft.AspNetCore.Components.Web.MouseEventArgs { ClientX = 120, ClientY = 40 });
        cut.WaitForAssertion(() => Assert.Contains("left: 120px", surface.Find("[data-operation-wait]").GetAttribute("style")), UnitTimeouts.Hang);
        Assert.NotNull(surface.Find("[data-wait-choice=infinite]"));
        // Removing is done by clicking W again, or by `Remove waitpoint` in the operation menu of the statement (not placed in the popover).
        Assert.Empty(surface.FindAll("[data-wait-choice=remove]"));

        surface.Find("[data-wait-ms]").Input("250");
        surface.Find("[data-wait-ms]").KeyDown("Enter");

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, requests.ObservationConfigurationCalls.Count);
            Assert.Equal(TimeSpan.FromMilliseconds(250), requests.ObservationConfigurationCalls[1].Row!.Wait);
            Assert.Empty(surface.FindAll("[data-operation-wait]"));
        }, UnitTimeouts.Hang);
    }

    /// <summary>A click outside or Esc closes it without requesting anything (the wait stays at the initial length). When W removes the wait, the popover is not shown. `∞` makes it infinite and closes.</summary>
    [Fact]
    public void WaitPopover_ShouldCloseWithoutRequesting_WhenDismissed_AndNotOpen_WhenTheWaitIsTakenAway()
    {
        using var context = CreateContext(out var requests, out _, out _);
        var cut = context.Render<CodeViewPane>();
        // The popovers (length, confirm) are shown by the one host in the window.
        var surface = context.Render<OperationSurfacePane>();
        void ClickW(int expectedCalls)
        {
            cut.Find("[data-line='1'] [data-gutter='W']").Click();
            cut.WaitForAssertion(() => Assert.Equal(expectedCalls, requests.ObservationConfigurationCalls.Count), UnitTimeouts.Hang);
        }

        // Place (popover) → close with Esc → remove (no popover)
        ClickW(1);
        surface.Find("[data-operation-wait]").KeyDown("Escape");
        Assert.Empty(surface.FindAll("[data-operation-wait]"));
        ClickW(2);
        Assert.Empty(surface.FindAll("[data-operation-wait]"));

        // Place (popover) → close by clicking outside → remove
        ClickW(3);
        surface.Find(".popover-catcher").Click();
        Assert.Empty(surface.FindAll("[data-operation-wait]"));
        ClickW(4);

        // A row with only a wait disappears entirely when W removes the wait.
        Assert.Null(requests.ObservationConfigurationCalls[3].Row);

        // Place (popover) → ∞
        ClickW(5);
        surface.Find("[data-wait-choice=infinite]").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(6, requests.ObservationConfigurationCalls.Count);
            Assert.Equal(Timeout.InfiniteTimeSpan, requests.ObservationConfigurationCalls[5].Row!.Wait);
            Assert.Empty(surface.FindAll("[data-operation-wait]"));
        }, UnitTimeouts.Hang);
    }

    /// <summary>If the row of the current set has a value recording, removes it (no confirmation, because it has no expressions). Existence is judged by intent (Configuration of the store), not by the Binding Report. Rows of other sets are not looked at.</summary>
    [Fact]
    public void ClickT_ShouldStopTracing_WhenTheCurrentSetTracesTheStatement()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.ObservationConfiguration = StateOf(Default(Row("src/App", 0), Row("src/App", 1)));
        requests.Rows[(ObservationSet.DefaultId, "src/App", 0)] = Row("src/App", 0);
        var cut = context.Render<CodeViewPane>();

        cut.Find("[data-line='1'] [data-gutter='T']").Click();

        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ObservationConfigurationOperation.UpdateRow, (int?)0), (call.Operation, call.StatementId));
            // A row with only a recording disappears entirely when it is removed.
            Assert.Null(call.Row);
        }, UnitTimeouts.Hang);
    }

    /// <summary>Even when only a set that is not current records the statement, the gutter adds to the current set (`default`).</summary>
    [Fact]
    public void ClickT_ShouldAddToTheCurrentSet_WhenOnlyAnotherSetTracesTheStatement()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.ObservationConfiguration = StateOf(Set("ai-probe", Row("src/App", 0)));
        var cut = context.Render<CodeViewPane>();

        cut.Find("[data-line='1'] [data-gutter='T']").Click();

        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal(ObservationSet.DefaultId, call.SetId);
            Assert.True(call.Row!.IsTracing);
        }, UnitTimeouts.Hang);
    }

    /// <summary>
    /// When the current set changes (a fact of the configuration), that set becomes where the gutter places and the basis of the off marks: an off row of a set that is not current has no mark before the change,
    /// and becomes an off mark after it; a click removes the value recording from the row of that set (no confirmation, because it has no expressions).
    /// </summary>
    [Fact]
    public void ClickT_ShouldEditTheCurrentSet_AndToneShouldFollowIt()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        var row = Row("src/App", 0) with { Trace = new TraceIntent(Enabled: false, []), Note = "n" };
        store.ObservationConfiguration = StateOf(Set("ai-probe", row));
        requests.Rows[("ai-probe", "src/App", 0)] = row;
        var cut = context.Render<CodeViewPane>();
        // The popovers (length, confirm) are shown by the one host in the window.
        var surface = context.Render<OperationSurfacePane>();
        Assert.Null(cut.Find("[data-line='1'] [data-gutter='T']").GetAttribute("data-tone"));

        store.ObservationConfiguration = ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(2, AcceptedObservationConfiguration.FromSets([Set("ai-probe", row)], "ai-probe")));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));

        cut.WaitForAssertion(() => Assert.Equal("off", cut.Find("[data-line='1'] [data-gutter='T']").GetAttribute("data-tone")), UnitTimeouts.Hang);
        cut.Find("[data-line='1'] [data-gutter='T']").Click();

        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ObservationConfigurationOperation.UpdateRow, "ai-probe", (int?)0), (call.Operation, call.SetId, call.StatementId));
            Assert.Equal(row with { Trace = null }, call.Row);
        }, UnitTimeouts.Hang);
        Assert.Empty(surface.FindAll("[data-operation-confirm]"));
    }

    /// <summary>
    /// When T removes a value recording that has expressions, it is confirmed in a popover (no backdrop) near the clicked point: `Remove` and the number of expressions that disappear with it. `Remove` removes it (with the expressions. The wait and note remain),
    /// and a click outside or Esc makes no request. Another click places a value recording without expressions again (no confirmation).
    /// </summary>
    [Fact]
    public void ClickT_ShouldConfirmInAPopover_BeforeTakingATraceWithExpressionsAway()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        var row = Row("src/App", 0, "claims", "user.Id") with { Wait = Timeout.InfiniteTimeSpan };
        store.ObservationConfiguration = StateOf(Default(row));
        requests.Rows[(ObservationSet.DefaultId, "src/App", 0)] = row;
        var cut = context.Render<CodeViewPane>();
        // The popovers (length, confirm) are shown by the one host in the window.
        var surface = context.Render<OperationSurfacePane>();

        cut.Find("[data-line='1'] [data-gutter='T']").Click(new Microsoft.AspNetCore.Components.Web.MouseEventArgs { ClientX = 80, ClientY = 30 });
        var popover = surface.Find("[data-operation-confirm]");
        Assert.Contains("left: 80px", popover.GetAttribute("style"));
        Assert.Contains("2", surface.Find("[data-operation-confirm]").TextContent);
        Assert.Empty(cut.FindAll("[data-confirm]"));
        Assert.Empty(requests.ObservationConfigurationCalls);

        surface.Find("[data-operation-confirm]").KeyDown("Escape");
        Assert.Empty(surface.FindAll("[data-operation-confirm]"));
        cut.Find("[data-line='1'] [data-gutter='T']").Click();
        surface.Find(".popover-catcher").Click();
        Assert.Empty(surface.FindAll("[data-operation-confirm]"));
        Assert.Empty(requests.ObservationConfigurationCalls);

        cut.Find("[data-line='1'] [data-gutter='T']").Click();
        surface.Find("[data-operation-confirm-choice=remove]").Click();

        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal(row with { Trace = null }, call.Row);
            Assert.Empty(surface.FindAll("[data-operation-confirm]"));
        }, UnitTimeouts.Hang);

        store.ObservationConfiguration = ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(2, AcceptedObservationConfiguration.FromSets([Default(row with { Trace = null })])));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
        cut.Find("[data-line='1'] [data-gutter='T']").Click();
        cut.WaitForAssertion(() =>
        {
            var put = requests.ObservationConfigurationCalls[^1].Row!;
            Assert.Equal(2, requests.ObservationConfigurationCalls.Count);
            Assert.True(put.IsTracing);
            Assert.Empty(put.Expressions);
        }, UnitTimeouts.Hang);
    }

    /// <summary>The tone of a mark (data-tone) comes from the intent of the current set (default): an off row becomes an off mark even without a binding.</summary>
    [Fact]
    public void Gutter_ShouldShowAnOffMark_WhenTheDefaultSetHasASwitchedOffRow()
    {
        using var context = CreateContext(out _, out _, out var store);
        store.ObservationConfiguration = StateOf(Default(Row("src/App", 0, "claims") with { Trace = TraceIntent.Of("claims") with { Enabled = false } }));
        var cut = context.Render<CodeViewPane>();

        var t = cut.Find("[data-line='1'] [data-gutter='T']");
        Assert.Equal(("off", "none"), (t.GetAttribute("data-tone"), t.GetAttribute("data-binding")));
        Assert.Null(cut.Find("[data-line='1'] [data-gutter='W']").GetAttribute("data-tone"));
    }

    /// <summary>data-pending only while the request is in progress. It disappears when the response returns (the acceptance is reflected after the fact comes back). A double click does not make a second request.</summary>
    [Fact]
    public void ClickT_ShouldShowPending_WhileTheRequestIsInFlight()
    {
        using var context = CreateContext(out var requests, out _, out _);
        var pending = new TaskCompletionSource<ObservationConfigurationAcceptance>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests.ObservationConfigurationHandler = _ => pending.Task;
        var cut = context.Render<CodeViewPane>();

        cut.Find("[data-line='1'] [data-gutter='T']").Click();
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-line='1'] [data-gutter='T']").GetAttribute("data-pending")), UnitTimeouts.Hang);
        Assert.Null(cut.Find("[data-line='1'] [data-gutter='W']").GetAttribute("data-pending"));

        cut.Find("[data-line='1'] [data-gutter='T']").Click();
        Assert.Single(requests.ObservationConfigurationCalls);

        pending.SetResult(ObservationConfigurationAcceptance.Accepted(1, []));
        cut.WaitForAssertion(() => Assert.Null(cut.Find("[data-line='1'] [data-gutter='T']").GetAttribute("data-pending")), UnitTimeouts.Hang);
    }

    /// <summary>The rejection notice bar is drawn from Notices (the store's copy), not from the response. Only those for the focused project whose Revision equals the current one: the latest 1 + the count of the rest. It disappears when the Revision advances.</summary>
    [Fact]
    public void RejectionNotice_ShouldComeFromStore_ForTheFocusedProject_WhileRevisionIsCurrent()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        requests.ObservationConfigurationHandler = _ => Task.FromResult(ObservationConfigurationAcceptance.Rejected(
            [new ObservationConfigurationValidationError(ObservationConfigurationValidationErrorKind.InvalidStatementId, "sets['default'].rows[0]", "-1")],
            currentRevision: 0));
        var cut = context.Render<CodeViewPane>();

        // Even if the response is a rejection, the pane does not show a notice bar by itself (the Notice is the only storage location).
        cut.Find("[data-line='1'] [data-gutter='T']").Click();
        cut.WaitForAssertion(() => Assert.Single(requests.ObservationConfigurationCalls), UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll(InteractionNotices));

        store.NoticeList.Add(Rejected(1, "src/Other", revision: 0, "InvalidStatementId at sets['default'].rows[0]"));
        store.NoticeList.Add(Rejected(2, "src/App", revision: 0, "InvalidStatementId at sets['default'].rows[0]: -1"));
        store.NoticeList.Add(Rejected(3, "src/App", revision: 0, "InvalidWait at sets['default'].rows[1]"));
        store.Raise(new ObservationChange(ObservationChangeKind.NoticeReported, Guid.Empty));

        cut.WaitForAssertion(() =>
        {
            var notice = cut.Find("[data-notice='observationConfigurationRejected']");
            Assert.Contains("rows[1]", notice.TextContent);
            Assert.Equal("1", notice.GetAttribute("data-notice-others"));
            Assert.DoesNotContain("src/Other", notice.GetAttribute("title"));
        }, UnitTimeouts.Hang);

        // When another change is accepted and the Revision advances, that rejection is no longer a rejection against the current configuration.
        store.ObservationConfiguration = StateOf(Default(Row("src/App", 0))) with { Snapshot = new ObservationConfigurationSnapshot(1, AcceptedObservationConfiguration.Empty) };
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(InteractionNotices)), UnitTimeouts.Hang);
    }

    /// <summary>A project whose `ProjectStableKey` is empty (built without `.rtd`) cannot be named by the configuration (state kind, project scope). The notice bar is always shown, and a click makes no request.</summary>
    [Fact]
    public void ProjectWithoutStableKey_ShouldShowConstantNotice_AndIgnoreClicks()
    {
        using var context = CreateContext(out var requests, out _, out _, projectStableKey: string.Empty);
        var cut = context.Render<CodeViewPane>();

        Assert.Contains(".rtd", cut.Find("[data-notice='projectKeyMissing']").TextContent);

        cut.Find("[data-line='1'] [data-gutter='T']").Click();

        Assert.Empty(requests.ObservationConfigurationCalls);
        Assert.Single(cut.FindAll(InteractionNotices));
    }

    /// <summary>If the request did not get through (an exception), the requestFailed notice bar is shown (local to this pane). The pane does not crash, and the bar disappears on the next click.</summary>
    [Fact]
    public void ClickT_ShouldShowRequestFailed_WhenTheRequestThrows()
    {
        using var context = CreateContext(out var requests, out _, out _);
        requests.ObservationConfigurationHandler = _ => Task.FromException<ObservationConfigurationAcceptance>(new InvalidOperationException("boom"));
        var cut = context.Render<CodeViewPane>();

        cut.Find("[data-line='1'] [data-gutter='T']").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.Find("[data-notice='requestFailed']").TextContent), UnitTimeouts.Hang);
        Assert.Null(cut.Find("[data-line='1'] [data-gutter='T']").GetAttribute("data-pending"));

        requests.ObservationConfigurationHandler = _ => Task.FromResult(ObservationConfigurationAcceptance.Accepted(1, []));
        cut.Find("[data-line='1'] [data-gutter='W']").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(InteractionNotices)), UnitTimeouts.Hang);
    }

    // The source in these tests is the current disk (no Build Snapshot), so the source authority notice bar is always shown. Only the bars for requests and configuration are counted.
    private const string InteractionNotices = "[data-notice]:not([data-notice='sourceDrift'])";

    private static Notice Rejected(long sequence, string projectStableKey, long revision, string detail) =>
        new(sequence, DateTimeOffset.UnixEpoch, NoticeKind.ObservationConfigurationRejected, null, null, projectStableKey, null, null, null, revision, detail);
}
