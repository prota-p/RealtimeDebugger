using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Scope;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.Tests.Unit.UI.Scope;

/// <summary>
/// The marks of a run (the run rows of the Explorer): the record has a loss (the entry to the sequence of facts), the screen's copy is not keeping up (a lamp. Goes out when it catches up), the successor is ambiguous.
/// </summary>
public sealed class RunMarksTests
{
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch;

    /// <summary>A failure to take in is "behind"; if retaking does not finish either, "not catching up"; cleared when it catches up.</summary>
    [Fact]
    public void DisplayLag_ShouldEscalate_ThenClearOnCatchUp()
    {
        var run = Run();
        Assert.Equal(RunDisplayLag.None, run.DisplayLag);

        run.ReportDisplayBehind();
        Assert.Equal(RunDisplayLag.Behind, run.DisplayLag);

        run.ReportDisplayBehind();
        run.ReportDisplayBehind();
        Assert.Equal(RunDisplayLag.NotCatchingUp, run.DisplayLag);

        run.MarkDisplayCaughtUp();
        Assert.Equal(RunDisplayLag.None, run.DisplayLag);
    }

    /// <summary>
    /// The loss mark is on runs whose record is not complete and on runs with something that could not be read in the Recording.
    /// It is not added for what could not be written only to the session files (the record of the screen is complete) (the same judgment as the number in the status bar).
    /// </summary>
    [Fact]
    public void RunRows_ShouldCarryRecordGap_AndDisplayLag()
    {
        var clean = Run();
        var sessionOnly = Run();
        sessionOnly.ApplyUnrecorded([new UnrecordedObservation(UnrecordedObservationReason.NotWrittenToSession, BuildId, "App", 3)]);
        var dropped = Run();
        dropped.ApplyUnrecorded([new UnrecordedObservation(UnrecordedObservationReason.InvalidRecord, null, null, 5)]);
        var unreadable = Run();
        unreadable.ApplyRecordingReadIssues([new RecordingProjectReadIssue(BuildId, "App", RecordingProjectReadStatus.Restored, RecordingMapState.Bundled, UnreadableLines: 2)]);
        var nodesNotRead = Run();
        nodesNotRead.ApplyRecordingNodeReadIssue(new RecordingNodeReadIssue(RecordingExecutionNodesReadStatus.Broken, 0));
        var behind = Run();
        behind.ReportDisplayBehind();
        RunState[] runs = [clean, sessionOnly, dropped, unreadable, nodesNotRead, behind];

        var view = ScopeTreeProjection.BuildRuns(runs, runs, clean.RunId, FocusMode.Live, isListOpen: true);
        ScopeRow[] rows = [view.Focused!, .. view.Others];

        Assert.Equal([false, false, true, true, true, false], rows.Select(row => row.HasRecordGap));
        Assert.Equal(
            [RunDisplayLag.None, RunDisplayLag.None, RunDisplayLag.None, RunDisplayLag.None, RunDisplayLag.None, RunDisplayLag.Behind],
            rows.Select(row => row.DisplayLag));
    }

    /// <summary>The loss mark of the heading shows, in its title, the list of reasons (the same text as the first row of Trace Log) and where the details are. Records of statements not in the Map are also told as part of "broken records". Not added to project rows.</summary>
    [Fact]
    public void Header_ShouldShowRecordGapBadge_WithReasons()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = Run();
        run.ApplyUnrecorded([new UnrecordedObservation(UnrecordedObservationReason.InvalidRecord, null, null, 5)]);
        store.Add(run);
        focus.SwitchRun(run.RunId);

        var cut = context.Render<ScopeTreePane>();

        var header = cut.Find("[data-explorer-run=focused] [data-scope-kind=run]");
        Assert.Equal("true", header.GetAttribute("data-run-incomplete"));
        var title = header.QuerySelector("[data-mark-overlay=problem]")!.GetAttribute("title")!;
        Assert.Contains("statement outside the instrumentation map", title);
        Assert.Contains("from tick 5", title);
        Assert.Contains("Trace Log", title);
        Assert.Null(header.QuerySelector("[data-run-badge=displayLag]"));
        Assert.Empty(cut.FindAll("[data-scope-kind=project][data-run-incomplete]"));
    }

    [Fact]
    public void Header_ShouldExplainUnregisteredBuilds_InTheRecordGapTitle()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = Run();
        run.ApplyUnrecorded([new UnrecordedObservation(UnrecordedObservationReason.ProjectNotRegistered, Guid.NewGuid(), null, 7)]);
        store.Add(run);
        focus.SwitchRun(run.RunId);

        var cut = context.Render<ScopeTreePane>();

        var header = cut.Find("[data-explorer-run=focused] [data-scope-kind=run]");
        Assert.Contains("unregistered build", header.QuerySelector("[data-mark-overlay=problem]")!.GetAttribute("title"));
    }

    /// <summary>The display lag is a lamp: the mark is shown only while it is on, its title changes by level (points to the log if not catching up), and it goes out on catching up. It is not made a Notice.</summary>
    [Fact]
    public void Header_ShouldShowDisplayLagLamp_UntilCaughtUp()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = Run();
        store.Add(run);
        focus.SwitchRun(run.RunId);
        var cut = context.Render<ScopeTreePane>();
        const string Header = "[data-explorer-run=focused] [data-scope-kind=run]";
        Assert.Null(cut.Find(Header).GetAttribute("data-display-lag"));

        run.ReportDisplayBehind();
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, run.RunId));
        cut.WaitForAssertion(() => Assert.Equal("behind", cut.Find(Header).GetAttribute("data-display-lag")), UnitTimeouts.Hang);
        Assert.Contains("next tick", cut.Find("[data-run-badge=displayLag]").GetAttribute("title"));

        run.ReportDisplayBehind();
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, run.RunId));
        cut.WaitForAssertion(() => Assert.Equal("notCatchingUp", cut.Find(Header).GetAttribute("data-display-lag")), UnitTimeouts.Hang);
        Assert.Contains("see the log", cut.Find("[data-run-badge=displayLag]").GetAttribute("title"));
        Assert.Empty(store.Notices);

        run.MarkDisplayCaughtUp();
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, run.RunId));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-run-badge=displayLag]")), UnitTimeouts.Hang);
        Assert.Null(cut.Find(Header).GetAttribute("data-display-lag"));
    }

    /// <summary>If the run of the Focus has ended and the successor is ambiguous (two here), the heading shows the number of candidates and a mark.</summary>
    [Fact]
    public void Header_ShouldMarkAnAmbiguousSuccessor()
    {
        using var context = CreateContext(out var store, out var focus);
        var old = Run(T0);
        old.MarkTerminated();
        store.Add(old);
        store.Add(Run(T0.AddSeconds(1)));
        store.Add(Run(T0.AddSeconds(2)));
        focus.SwitchRun(old.RunId);

        var cut = context.Render<ScopeTreePane>();

        var header = cut.Find("[data-explorer-run=focused] [data-scope-kind=run]");
        Assert.Equal("2", header.GetAttribute("data-run-candidates"));
        Assert.Equal("false", header.GetAttribute("data-run-running"));
        Assert.NotEmpty(header.QuerySelector("[data-run-badge=ambiguous]")!.GetAttribute("title")!);
        Assert.NotEmpty(header.QuerySelector(".heat-bar")!.GetAttribute("title")!);
    }

    private static RunState Run(DateTimeOffset? startedAt = null)
    {
        var run = new RunState(Guid.NewGuid(), new RunSummary(1, "App.exe", "DEV-01", "App", "app", startedAt ?? T0));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", InstrumentationMapFactory.Map(buildId: BuildId, files: [InstrumentationMapFactory.File("A.cs")]), ProjectSourceSnapshot.Unknown));
        return run;
    }

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }
}
