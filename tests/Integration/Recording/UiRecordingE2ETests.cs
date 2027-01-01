using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.FocusLinks;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Components.Policies;
using RealtimeDebugger.UI.Components.StatusBar;
using RealtimeDebugger.UI.Components.Timeline;
using RealtimeDebugger.UI.Components.Toolbar;
using RealtimeDebugger.UI.Components.TraceLog;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Integration.Recording;

/// <summary>
/// Real debuggee → Freeze (the exit for requests) → reload the list → open (the store's reader) → the snapshot at the end of the recording matches live → Focus to the Recording → Code renders the code of that time without intent marks.
/// </summary>
/// <remarks>
/// Then, in the same test: clicking a Trace Log row moves all panes to that tick → return to LIVE → clicking the live strip pins to that tick without a Freeze → Freeze only saves.
/// Freeze needs a `.rtd` root, so this has a temporary root.
/// </remarks>
[Collection(DebuggeeIntegrationCollections.C)]
[Trait("Category", "Integration")]
public sealed class UiRecordingE2ETests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-ui-recording-e2e-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A failure to clean up the temporary directory does not affect the test result.
        }
    }

    [Fact]
    public async Task Freeze_ThenOpen_ShouldShowTheRecordingWithoutIntent_AndReturnToLive()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        Directory.CreateDirectory(Path.Combine(_root, ".rtd", "config"));
        context.Services.AddRealtimeDebugger(options =>
        {
            options.Port = TestPorts.DebuggerServer;
            options.RtdRootPath = _root;
        });
        context.Services.AddDebuggerUi();
        context.Services.AddSingleton<ISourceFileReader, TestSourceFileReader>();

        var debuggerHost = context.Services.GetRequiredService<DebuggerHost>();
        context.Services.ActivateDebuggerUi();
        await debuggerHost.StartAsync(ct);

        try
        {
            await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
            var store = context.Services.GetRequiredService<IObservationState>();
            var focus = context.Services.GetRequiredService<FocusState>();
            var requests = context.Services.GetRequiredService<IDebuggerRequests>();

            // 1) The run and the project appear in the store; place Tracepoints and make values flow
            RunState? run = null;
            RunProjectState? project = null;
            await TestWait.UntilAsync(
                () => (run = store.Runs.FirstOrDefault(candidate => candidate.ProcessId == debuggee.ProcessId)) is not null && (project = run.Projects.FirstOrDefault(candidate => candidate.ProjectName == "WorkloadApp")) is not null,
                "run and WorkloadApp project appeared in the store",
                ct);
            var observedProcess = debuggerHost.GetProcesses().Single(process => process.RunId == run!.RunId);
            var revision = await DebuggeeScenario.EnableAllTracepointsAsync(debuggerHost, observedProcess.GetProject(project!.BuildId)!, ct);
            await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(debuggerHost, observedProcess, revision, ct);
            await debuggee.SendLineAsync(TestConstants.DebugeeCommands.Trace);

            int hitStatement = -1;
            await TestWait.UntilAsync(
                // Select a hit that has an Object variable (used in 5b for the expand entry and the free expression Inspect).
                () => (hitStatement = Enumerable.Range(0, project!.InstrumentationMap.StatementMappings.Count).FirstOrDefault(id => project.LatestRecordedValueOf(id) is { } latest && latest.Hit.Locals.Any(variable => variable.Kind == VariableKind.Object), -1)) >= 0,
                "recorded value with an object variable reached the store",
                ct);

            // 2) Freeze (a request) → it comes onto the list without asking for a reread (the debugger tells the store that the Recordings changed)
            var frozen = await requests.FreezeAsync("ui recording e2e", ct);
            Assert.NotNull(frozen);
            var recordingId = frozen.Summary.RecordingId;
            await TestWait.UntilAsync(
                () => store.Recordings.Any(candidate => candidate.RecordingId == recordingId), "the saved Recording came onto the list", ct);

            // 3) Open → the snapshot is at the end of the recording and matches the live snapshot of the same tick (the UI path of round-trip identity)
            Assert.Equal(RecordingOpenResult.Opened, await store.OpenRecordingAsync(recordingId, ct));
            var opened = DebuggerAssertions.AssertOpenedRecording(store, recordingId);
            var recordedRun = opened.FindRun(run!.RunId);
            Assert.NotNull(recordedRun);
            var recordedProject = recordedRun.FindProject(project!.BuildId);
            Assert.NotNull(recordedProject);
            var end = opened.TickRangeOf(run.RunId)!.Value.To;
            Assert.Equal(end, recordedRun.TickSeq);
            Assert.False(recordedRun.IsRunning);
            Assert.NotNull(recordedProject.BuildSnapshotDirectory);
            // A normal Recording has no unreadable projects and no lines that could not be read, and the record of the run is complete (the first row of the Trace Log does not appear).
            Assert.Empty(opened.UnreadableProjectsOf(run.RunId));
            Assert.Empty(recordedRun.RecordingReadIssues);
            Assert.Null(recordedRun.RecordingNodeReadIssue);
            Assert.Empty(recordedRun.Unrecorded);

            var liveAtEnd = debuggerHost.CaptureObservationSnapshot(run.RunId, project.BuildId, end);
            Assert.NotNull(liveAtEnd);
            for (var statementId = 0; statementId < project.InstrumentationMap.StatementMappings.Count; statementId++)
            {
                Assert.Equal(liveAtEnd.LastHitSeqOf(statementId), recordedProject.LastHitSeqOfStatement(statementId));
                var live = liveAtEnd.LatestTraceOf(statementId);
                var recorded = recordedProject.LatestRecordedValueOf(statementId);
                Assert.Equal(live?.TickSeq, recorded?.TickSeq);
                // The value tree remains with its name, type, kind and summary (RecordingReadServiceTests pins the children).
                Assert.Equal(live?.Hit.Locals.Select(v => (v.Name, v.TypeName, v.Kind, v.Summary)), recorded?.Hit.Locals.Select(v => (v.Name, v.TypeName, v.Kind, v.Summary)));
            }

            Assert.NotNull(recordedProject.LatestRecordedValueOf(hitStatement));

            // 4) Focus to the Recording (the tick is latest = Seek Policy places the snapshot at the end of the recording and does not write back to the Focus). Code renders the code of that time (the bundled snapshot) without intent marks, and the toolbar shows Recording mode
            var seekPolicy = context.Render<SeekPolicyPane>();
            var focusUrl = context.Render<FocusUrlPolicyPane>();
            // The URL gives file as a relative path. Focus Place Policy is what puts that name in the Focus.
            _ = context.Render<FocusPlacePolicyPane>();
            var navigation = context.Services.GetRequiredService<NavigationManager>();
            var code = context.Render<CodeViewPane>();
            var toolbar = context.Render<ToolbarPane>();
            var fileIndex = project.InstrumentationMap.StatementMappings[hitStatement].FileId;
            await code.InvokeAsync(() => focus.EnterRecording(recordingId, run.RunId, project.BuildId, fileIndex, null, null, tickSeq: null));
            Assert.False(focus.IsPinned);
            Assert.Equal(end, store.OpenedRecording!.FindRun(run.RunId)!.TickSeq);

            code.WaitUntil(
                () =>
                {
                    var view = code.Find("[data-pane-content=Code]");
                    Assert.Equal("snapshot", view.GetAttribute("data-source-authority"));
                    Assert.NotEmpty(code.FindAll("[data-line]"));
                    Assert.Empty(code.FindAll("[data-gutter]"));
                    Assert.NotEmpty(code.FindAll("[data-stmt-id]"));
                    // For a normal Recording (both the Build Snapshot and the Map are bundled), no Recording-scope notice bar appears.
                    Assert.Empty(code.FindAll("[data-notice]"));
                });
            toolbar.WaitUntil(
                () =>
                {
                    var pane = toolbar.Find("[data-pane-content=Toolbar]");
                    Assert.Equal("recording", pane.GetAttribute("data-mode"));
                    Assert.Equal(recordingId, pane.GetAttribute("data-recording-id"));
                });

            // 5) Clicking a hit row of the Trace Log = go to that statement + the tick of that row. All panes render as of that tick
            var traceLog = context.Render<TraceLogPane>();
            var statusBar = context.Render<StatusBarPane>();
            var values = context.Render<ValuesPane>();
            traceLog.WaitUntil(() => Assert.NotEmpty(traceLog.FindAll("[data-row-kind=hit]")));

            IElement HitRow() => traceLog.FindAll("[data-row-kind=hit]").First(row => row.GetAttribute("data-stmt-id") == hitStatement.ToString());
            var rowTick = ulong.Parse(HitRow().GetAttribute("data-tick")!);
            Assert.True(rowTick <= end);
            await BunitClicks.ClickAsync(traceLog, HitRow);
            Assert.Equal((rowTick, hitStatement), (focus.TickSeq, focus.StatementId));
            statusBar.WaitUntil(() => Assert.Equal(rowTick.ToString(), statusBar.Find("[data-focus-tick]").GetAttribute("data-focus-tick")));
            values.WaitUntil(
                () =>
                {
                    var pane = values.Find("[data-pane-content=Values]");
                    // The Latest Recorded Value as of that tick (a hit at or before the tick of the row), and the mark is on that hit row.
                    Assert.Equal(hitStatement.ToString(), pane.GetAttribute("data-stmt-id"));
                    Assert.True(ulong.Parse(pane.GetAttribute("data-tick")!) <= rowTick);
                    Assert.Equal([rowTick.ToString()], traceLog.FindAll("[data-cursor=true]").Select(row => row.GetAttribute("data-tick")));
                });

            // 5b) Inspect goes to live even while viewing a Recording. The debuggee is alive, so it is enabled, and the evaluation of a free expression returns as a LIVE result
            var valuesPane = values.Find("[data-pane-content=Values]");
            Assert.Equal("true", valuesPane.GetAttribute("data-run-running"));
            Assert.Equal("true", valuesPane.GetAttribute("data-inspect-enabled"));
            Assert.Empty(values.FindAll("[data-values-badge=terminated]"));
            var objectVariable = recordedProject.LatestRecordedValueOf(hitStatement)!.Hit.Locals.First(variable => variable.Kind == VariableKind.Object).Name;

            // An Object variable of a recorded value keeps its kind, so it has an expand entry; opening it shows the boundary row, and opening the boundary row brings in the live children.
            var objectRow = values.Find($"[data-var-expr='{objectVariable}']");
            Assert.Equal("object", objectRow.GetAttribute("data-var-kind"));
            Assert.False(objectRow.QuerySelector("[data-row-action=expand]")!.HasAttribute("disabled"));
            await BunitClicks.ClickAsync(values, $"[data-var-expr='{objectVariable}'] [data-row-action=expand]");
            await BunitClicks.ClickAsync(values, "[data-var-group=live-boundary] [data-row-action=expand]");
            values.WaitUntil(
                () =>
                {
                    Assert.Empty(values.FindAll("[data-inspect-status]"));
                    var liveChildren = values.FindAll("[data-source='live'][data-var-expr]");
                    Assert.NotEmpty(liveChildren);
                    Assert.All(liveChildren, child => Assert.StartsWith(objectVariable + ".", child.GetAttribute("data-var-expr")!));
                });

            // A free expression goes to live in the same way.
            values.Find("[data-inspect-input]").Input(objectVariable);
            values.Find("[data-inspect-form]").Submit();
            values.WaitUntil(
                () =>
                {
                    Assert.Empty(values.FindAll("[data-inspect-status]"));
                    Assert.NotEmpty(values.FindAll($"[data-var-expr='{objectVariable}'][data-source='live']"));
                });

            // 5c) Pressing the click area of the timeline is also an entry to the same seek (click position → column → first tick of that column)
            var timeline = context.Render<TimelinePane>();
            // The container (TimelineViewport) decides the visible range, so read it after it has finished moving to where the cursor is visible.
            timeline.WaitUntil(
                () =>
                {
                    var settled = timeline.Find("[data-pane-content=Timeline]");
                    Assert.InRange(
                        ulong.Parse(settled.GetAttribute("data-cursor-tick")!),
                        ulong.Parse(settled.GetAttribute("data-tick-from")!),
                        ulong.Parse(settled.GetAttribute("data-tick-to")!));
                });
            var plot = timeline.Find("[data-pane-content=Timeline]");
            var visibleFrom = ulong.Parse(plot.GetAttribute("data-tick-from")!);
            var visibleTo = ulong.Parse(plot.GetAttribute("data-tick-to")!);
            var ticksPerColumn = int.Parse(plot.GetAttribute("data-scale")!);
            Assert.True(visibleTo <= end);

            // To see the Focus move, choose a column whose tick differs from the current Focus tick (the visible range of a Recording does not move, so the expected tick is fixed too).
            var column = TimelineProjection.TickOfColumn(0, visibleFrom, ticksPerColumn) == focus.TickSeq ? 1 : 0;
            var columnTick = TimelineProjection.TickOfColumn(column, visibleFrom, ticksPerColumn);
            Assert.True(columnTick <= visibleTo);
            await BunitClicks.ClickAsync(timeline, "[data-timeline-click]", new MouseEventArgs { OffsetX = (column * TimelineProjection.ColumnPx) + 1 });
            Assert.Equal(columnTick, focus.TickSeq);

            // The first tick of the pressed column becomes the Focus tick, and the cursor and the snapshot (the tick in the status bar) align to it.
            timeline.WaitUntil(
                () =>
                {
                    Assert.Equal(columnTick.ToString(), timeline.Find("[data-pane-content=Timeline]").GetAttribute("data-cursor-tick"));
                    Assert.Equal(columnTick.ToString(), statusBar.Find("[data-focus-tick]").GetAttribute("data-focus-tick"));
                });

            // 6) Return to LIVE with the LIVE side of the source switch (same run + build, so the place is carried over; same run, so the pinned tick is carried over too). The intent marks come back
            await BunitClicks.ClickAsync(toolbar, "[data-toolbar-action=live]");
            Assert.Empty(toolbar.FindAll("[data-recordings=open]"));
            Assert.Equal((FocusMode.Live, (ulong?)columnTick), (focus.Mode, focus.TickSeq));
            Assert.Equal((run.RunId, project.BuildId, fileIndex), (focus.RunId!.Value, focus.BuildId!.Value, focus.FileIndex!.Value));
            code.WaitUntil(() => Assert.NotEmpty(code.FindAll("[data-gutter]")));
            toolbar.WaitUntil(() => Assert.Equal("live", toolbar.Find("[data-pane-content=Toolbar]").GetAttribute("data-mode")));

            // 7) Close → the snapshot of the Opened Recording is removed (the Focus is already LIVE)
            store.CloseRecording(recordingId);
            Assert.Null(store.OpenedRecording);
            _ = seekPolicy;

            // 8) Clicking the live strip = pin to that tick without a Freeze (the source stays LIVE; the facts in the window can be read without a Freeze)
            var listedBefore = store.Recordings.Select(listed => listed.RecordingId).ToHashSet();
            timeline.WaitUntil(
                () => Assert.Equal("true", timeline.Find("[data-pane-content=Timeline]").GetAttribute("data-seekable")));

            ulong clickedTick = 0;
            await BunitClicks.ClickAsync(
                timeline,
                "[data-timeline-click]",
                () =>
                {
                    // Decide the press position and the expected tick within the same single pass. The target is a tick whose record surely remains (the end of the first Recording).
                    var live = timeline.Find("[data-pane-content=Timeline]");
                    var from = ulong.Parse(live.GetAttribute("data-tick-from")!);
                    var scale = int.Parse(live.GetAttribute("data-scale")!);
                    var column = end > from ? (int)((end - from) / (ulong)scale) : 0;
                    clickedTick = TimelineProjection.TickOfColumn(column, from, scale);
                    return new MouseEventArgs { OffsetX = (column * TimelineProjection.ColumnPx) + 1 };
                });

            // No Freeze happens (the list does not grow), and it is pinned to the pressed tick while staying LIVE. The snapshot is the "pinned snapshot" of this tab, and the toolbar says pinned
            Assert.Equal(listedBefore.Count, store.Recordings.Count);
            Assert.Equal((FocusMode.Live, (ulong?)clickedTick), (focus.Mode, focus.TickSeq));
            Assert.Equal(clickedTick, store.PinnedLive?.TickSeq);
            timeline.WaitUntil(
                () =>
                {
                    Assert.Equal(clickedTick.ToString(), statusBar.Find("[data-focus-tick]").GetAttribute("data-focus-tick"));
                    Assert.Equal("pinned", toolbar.Find(".toolbar-time").GetAttribute("data-time-position"));
                    Assert.Equal("pinned", timeline.Find("[data-pane-content=Timeline]").GetAttribute("data-time-position"));
                });

            // 8a) The URL is a copy of the Focus: pinned in LIVE has tick without recording
            _ = focusUrl;
            var selectedStatement = focus.StatementId!.Value;
            var projectKey = project.InstrumentationMap.ProjectStableKey;
            var filePath = project.InstrumentationMap.FileMappings[fileIndex].FileRelativePath.Replace('\\', '/');
            var place = $"build={project.BuildId}&project={Uri.EscapeDataString(projectKey)}&path={Uri.EscapeDataString(filePath)}";
            toolbar.WaitUntil(() => Assert.Equal(
                $"?run={run.RunId}&{place}&statement={selectedStatement}&tick={clickedTick}",
                new Uri(navigation.Uri).Query));

            // 8b) Freeze only saves: the list grows by 1, but it is not opened, and the Focus (the source and the pinned tick) does not change
            await BunitClicks.ClickAsync(toolbar, "[data-toolbar-action=freeze]");
            toolbar.WaitUntil(() => Assert.Equal(listedBefore.Count + 1, store.Recordings.Count));
            var frozenByClick = store.Recordings.Select(listed => listed.RecordingId).Single(id => !listedBefore.Contains(id));
            Assert.Equal((FocusMode.Live, (ulong?)clickedTick), (focus.Mode, focus.TickSeq));
            Assert.Null(store.OpenedRecording);

            // 8c) Open that Recording and switch the source. It is the same run, so the pinned tick is carried over, and recording is added to the URL
            Assert.Equal(RecordingOpenResult.Opened, await store.OpenRecordingAsync(frozenByClick, ct));
            await BunitClicks.ClickAsync(toolbar, "[data-toolbar-action=recordings]");
            toolbar.WaitUntil(() => Assert.Equal("true", toolbar.Find($"[data-recording-row][data-recording-id='{frozenByClick}']").GetAttribute("data-opened")));
            await BunitClicks.ClickAsync(toolbar, $"[data-recording-row][data-recording-id='{frozenByClick}']");
            Assert.Equal((FocusMode.Recording, frozenByClick, (ulong?)clickedTick), (focus.Mode, focus.RecordingId, focus.TickSeq));
            var clickedRange = DebuggerAssertions.AssertOpenedRecording(store, frozenByClick).TickRangeOf(run.RunId)!.Value;
            Assert.InRange(clickedTick, clickedRange.From, clickedRange.To);
            Assert.Null(store.PinnedLive);
            Assert.Equal(
                $"?recording={frozenByClick}&run={run.RunId}&{place}&statement={selectedStatement}&tick={clickedTick}",
                new Uri(navigation.Uri).Query);

            // 9) Even when another tab (a store of another scope) opens another Recording and seeks, the snapshot and the Focus of this tab do not move (snapshots are per tab; what Observation loaded is shared by lease)
            using (var otherTab = context.Services.CreateScope())
            {
                var otherStore = otherTab.ServiceProvider.GetRequiredService<IObservationState>();

                // 9a) Passing this URL to another tab opens the same Recording and resolves to the same place (runs the rule that resolves it on the snapshot of a real Recording; the unit tests cover the work of the invisible pane)
                var link = FocusLink.Parse(navigation.Uri);
                Assert.Equal(RecordingOpenResult.Opened, await otherStore.OpenRecordingAsync(link.RecordingId!, ct));
                var restored = FocusUrlPolicy.Resolve(link, DebuggerAssertions.AssertOpenedRecording(otherStore, link.RecordingId!));
                Assert.Equal(new FocusSnapshot(frozenByClick, run.RunId, project.BuildId, fileIndex, null, selectedStatement, clickedTick) { ProjectStableKey = projectKey, FileRelativePath = filePath }, restored);
                otherStore.CloseRecording(frozenByClick);

                Assert.Equal(RecordingOpenResult.Opened, await otherStore.OpenRecordingAsync(recordingId, ct));
                var otherRange = DebuggerAssertions.AssertOpenedRecording(otherStore, recordingId).TickRangeOf(run.RunId)!.Value;
                Assert.Equal(SeekResult.Placed, otherStore.Seek(recordingId, run.RunId, otherRange.From));
                Assert.Equal(otherRange.From, DebuggerAssertions.AssertOpenedRecording(otherStore, recordingId).FindRun(run.RunId)!.TickSeq);

                Assert.Equal(frozenByClick, store.OpenedRecording?.RecordingId);
                Assert.Equal(clickedTick, DebuggerAssertions.AssertOpenedRecording(store, frozenByClick).FindRun(run.RunId)!.TickSeq);
                Assert.Equal(clickedTick, focus.TickSeq);

                // The number of loaded Recordings (a state of the whole debugger) is 2, and looks the same from every tab
                Assert.Equal(2, store.OpenedRecordingUsage.Count);
                Assert.Equal(store.OpenedRecordingUsage, otherStore.OpenedRecordingUsage);
            }

            // The other tab closed (its scope ended), so its lease is returned and the number goes back to 1
            Assert.Equal(1, store.OpenedRecordingUsage.Count);

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggerHost.StopAsync(ct);
        }
    }
}
