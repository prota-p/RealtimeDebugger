using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Components.Policies;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Integration.Recording;

/// <summary>
/// Checks with a real debuggee that when a Recording is sought to tick T, the values, waited and held all align "as of T".
/// Each kind of fact is folded differently (recorded value = last hit at or before T / waited = decay from T / held = stopped (held) at T),
/// so this compares 2 points of the same Recording and pins that the tick, not the mode, decides the answer.
/// </summary>
[Collection(DebuggeeIntegrationCollections.D)]
[Trait("Category", "Integration")]
public sealed class UiRecordingFactsE2ETests : IDisposable
{
    /// <summary>The length of the wait. A value longer than a tick (100 ms) that does not affect the waiting time of the test.</summary>
    private static readonly TimeSpan WaitDuration = TimeSpan.FromMilliseconds(300);

    /// <summary>The number of ticks that surely leaves the window of the mark (10 ticks). Compares the 2 points W and W + this number.</summary>
    private const ulong AgingTicks = 20;

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-ui-recording-facts-e2e-" + Guid.NewGuid().ToString("N"))).FullName;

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
    public async Task Recording_ShouldShowValuesWaitedAndHeld_AtTheSeekedTick()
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
            var seekPolicy = context.Render<SeekPolicyPane>();
            var code = context.Render<CodeViewPane>();
            var values = context.Render<ValuesPane>();

            // 1) When the run and the project appear, look up the `Console.ReadLine()` statement from the Map and make it the Focus
            RunProjectState? project = null;
            code.WaitUntil(
                () => project = Assert.Single(Assert.Single(store.Runs).Projects, candidate => candidate.ProjectName == "WorkloadApp"));
            var run = store.Runs[0];
            var (fileIndex, statementId) = DebuggeeScenario.FindStatement(project!, "Program.cs", "Console.ReadLine()");
            var stableKey = project!.InstrumentationMap.ProjectStableKey;
            await code.InvokeAsync(() => focus.SelectFile(run.RunId, project.BuildId, fileIndex));
            await code.InvokeAsync(() => focus.SelectStatement(statementId));

            // 2) Place a finite WaitPoint (300 ms) and a Tracepoint, wait by the Applied Report until they take effect, then send ping once to reach the gate.
            //    The ReadLine waiting now started before the application, so it is not held; the hit and the wait happen at the next ReadLine statement, after ping makes the loop go one iteration
            //    (the fact of having waited and the recorded value do not disappear, so there is no need to keep sending)
            var observedProcess = debuggerHost.GetProcesses().Single(process => process.RunId == run.RunId);
            var waiting = await debuggerHost.PutObservationSetAsync(Default(Unanchored(stableKey, statementId) with { Wait = WaitDuration }), ct);
            await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(debuggerHost, observedProcess, waiting.Revision, ct);
            await debuggee.SendLineAsync("ping");
            await TestWait.UntilAsync(
                () => project.Waited.ContainsKey(statementId) && project.LatestRecordedValueOf(statementId) is not null,
                "finite WaitPoint gate entered and value recorded",
                ct);

            // Take W while the gate is alive (removing it releases the waiting thread midway, and the last waited becomes shorter than the configured value).
            var waitedFact = project.Waited[statementId];

            // 3) Stop the waits, and extend the recording until the tick of the last wait leaves the window (the recorded range grows with ticks that have activity, so keep sending ping)
            var released = await debuggerHost.PutObservationSetAsync(Default(Unanchored(stableKey, statementId)), ct);
            await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(debuggerHost, observedProcess, released.Revision, ct);
            ulong lastWaitedTick;
            ulong agedTick;
            using (var pings = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var pingTask = DebuggeeLifecycleHelper.SendCommandsUntilCancelledAsync(debuggee, "ping", pings.Token);
                try
                {
                    // Sending started after waiting for the application of the revision without the gate, so later executions do not wait. Before reading the last waited, wait for the fact that the statement ran without waiting
                    // (the fact of having waited is sent and read separately from the hit, so this avoids missing what arrives late).
                    await WaitUntilStatementRunsWithoutWaitingAsync(project, statementId, ct);
                    lastWaitedTick = project.Waited[statementId].TickSeq;
                    agedTick = lastWaitedTick + AgingTicks;
                    // The end of the recorded range is "the last tick with activity", so send ping until the statement is hit a little past the target tick
                    // (ticks advance even without activity; on a slow CI the debuggee does not keep up with ping, and only the ticks go ahead).
                    await TestWait.UntilAsync(() => project.LastHitSeqOfStatement(statementId), tick => tick >= agedTick + 5, "statement hit past the waited window", ct);
                }
                finally
                {
                    await pings.CancelAsync();
                    await pingTask;
                }
            }

            var waitedTick = waitedFact.TickSeq;

            // No new wait happens after the gate is removed (if one did, the comparison of the 2 points below would lose its meaning).
            Assert.Equal(lastWaitedTick, project.Waited[statementId].TickSeq);
            Assert.True(waitedTick <= lastWaitedTick);

            // 4) Freeze → open → seek to W. waited is the darkest (age 0), and Values shows the value of the last hit at or before W
            var frozen = await requests.FreezeAsync("recording facts: waited", ct);
            Assert.NotNull(frozen);
            var waitedRecording = frozen.Summary.RecordingId;
            Assert.Equal(RecordingOpenResult.Opened, await store.OpenRecordingAsync(waitedRecording, ct));
            // Both of the 2 points compared are inside the recorded range (if outside, Seek Policy would clamp them to the edge, and it would not be a comparison).
            var waitedRange = DebuggerAssertions.AssertOpenedRecording(store, waitedRecording).TickRangeOf(run.RunId)!.Value;
            Assert.InRange(waitedTick, waitedRange.From, waitedRange.To);
            // If out of range, compare with the last hit of live (if live has hits past the range, the cause is on the recording side; if not, ping did not arrive)
            Assert.True(agedTick >= waitedRange.From && agedTick <= waitedRange.To,
                $"aged tick {agedTick} is outside the recorded range {waitedRange.From}-{waitedRange.To} " +
                $"(live tick {run.TickSeq}, live last hit of the statement {project.LastHitSeqOfStatement(statementId)}).");
            await code.InvokeAsync(() => focus.EnterRecording(waitedRecording, run.RunId, project.BuildId, fileIndex, null, statementId, waitedTick));
            Assert.Equal(waitedTick, focus.TickSeq);

            // On failure, tells where the inconsistency was: the snapshot of the recording, the screen or the Focus (it failed only on a slow CI, so leave the facts before reproducing it)
            string WaitedAtSeekState()
            {
                var snapshot = debuggerHost.CaptureObservationSnapshot(waitedRecording, run.RunId, project.BuildId, waitedTick);
                var recorded = snapshot is null ? "no snapshot" : snapshot.Waited.TryGetValue(statementId, out var fact) ? $"tick {fact.TickSeq} / {fact.WaitMs} ms" : "none";
                return $"W {waitedTick} ({waitedFact.WaitMs} ms), last waited {lastWaitedTick}, recorded range {waitedRange.From}-{waitedRange.To}, " +
                       $"recorded waited at W: {recorded}, focus {focus.Mode} tick {focus.TickSeq}, segment: {code.Find($"[data-stmt-id='{statementId}']").OuterHtml}";
            }

            code.WaitUntil(
                () =>
                {
                    var segment = code.Find($"[data-stmt-id='{statementId}']");
                    Assert.True(segment.GetAttribute("data-waited") == "true", WaitedAtSeekState());
                    Assert.True(segment.GetAttribute("data-waited-intensity") == "10", WaitedAtSeekState());
                    // The waited time is shown as the fact at W as it is (the unit tests of the gate check the accuracy of the time, so it is not compared with the wall clock).
                    Assert.Equal(waitedFact.WaitMs.ToString(), segment.GetAttribute("data-waited-ms"));
                });
            values.WaitUntil(
                () =>
                {
                    var pane = values.Find("[data-pane-content=Values]");
                    Assert.Equal(statementId.ToString(), pane.GetAttribute("data-stmt-id"));
                    Assert.Equal("recorded", pane.GetAttribute("data-values-state"));
                    Assert.True(ulong.Parse(pane.GetAttribute("data-tick")!) <= waitedTick);
                    Assert.Equal("true", pane.GetAttribute("data-waited"));
                });

            // 5) Go to "20 ticks after the last wait" in the same Recording. It has left the window, so only the waited mark disappears (the fact remains)
            await code.InvokeAsync(() => focus.SeekTo(agedTick));
            code.WaitUntil(
                () => Assert.Null(code.Find($"[data-stmt-id='{statementId}']").GetAttribute("data-waited")));
            values.WaitUntil(
                () =>
                {
                    var pane = values.Find("[data-pane-content=Values]");
                    Assert.Null(pane.GetAttribute("data-waited"));
                    Assert.Equal("recorded", pane.GetAttribute("data-values-state"));
                });

            // 6) Return to LIVE, place an indefinite WaitPoint and make it held (remember the tick before the gate is placed)
            await code.InvokeAsync(() => focus.ReturnToLive(run.RunId, project.BuildId, fileIndex, null, statementId));
            var beforeHeld = run.TickSeq;
            var held = await debuggerHost.PutObservationSetAsync(Default(Unanchored(stableKey, statementId) with { Wait = System.Threading.Timeout.InfiniteTimeSpan }), ct);

            //    Wait by the Applied Report until it takes effect, then send ping only once (the loop goes one iteration, and the thread is held at the next ReadLine statement)
            await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(debuggerHost, observedProcess, held.Revision, ct);
            await debuggee.SendLineAsync("ping");
            await TestWait.UntilAsync(() => project.Held.ContainsKey(statementId), "infinite WaitPoint gate entered", ct);

            // 7) The second Freeze → open → held at the end (while stopped), not held at the tick before the gate was placed
            var heldFrozen = await requests.FreezeAsync("recording facts: held", ct);
            Assert.NotNull(heldFrozen);
            var heldRecording = heldFrozen.Summary.RecordingId;
            Assert.Equal(RecordingOpenResult.Opened, await store.OpenRecordingAsync(heldRecording, ct));
            var heldRange = DebuggerAssertions.AssertOpenedRecording(store, heldRecording).TickRangeOf(run.RunId)!.Value;
            await code.InvokeAsync(() => focus.EnterRecording(heldRecording, run.RunId, project.BuildId, fileIndex, null, statementId, tickSeq: null));
            Assert.False(focus.IsPinned);
            Assert.Equal(heldRange.To, store.OpenedRecording!.FindRun(run.RunId)!.TickSeq);
            code.WaitUntil(
                () => Assert.Equal("true", code.Find($"[data-stmt-id='{statementId}']").GetAttribute("data-held")));

            Assert.InRange(beforeHeld, heldRange.From, heldRange.To);
            await code.InvokeAsync(() => focus.SeekTo(beforeHeld));
            code.WaitUntil(
                () => Assert.Null(code.Find($"[data-stmt-id='{statementId}']").GetAttribute("data-held")));

            // 8) Even after the release, the facts of that time in the Recording do not change, and only the held of LIVE disappears
            await debuggerHost.PutObservationSetAsync(Default(), ct);
            await TestWait.UntilAsync(() => !project.Held.ContainsKey(statementId), "held released", ct);
            await code.InvokeAsync(() => focus.SeekTo(heldRange.To));
            code.WaitUntil(
                () => Assert.Equal("true", code.Find($"[data-stmt-id='{statementId}']").GetAttribute("data-held")));
            await code.InvokeAsync(() => focus.ReturnToLive(run.RunId, project.BuildId, fileIndex, null, statementId));
            code.WaitUntil(
                () => Assert.Null(code.Find($"[data-stmt-id='{statementId}']").GetAttribute("data-held")));

            // 9) Pin to W while staying LIVE, without going through a Freeze. The same facts as when viewing W in the Recording appear (waited is the darkest), and the intent marks stay because it is LIVE.
            //    The live run stays at the latest, and `Latest` returns to the latest snapshot (waited has left the window)
            await code.InvokeAsync(() => focus.SeekTo(waitedTick));
            Assert.Equal((FocusMode.Live, waitedTick), (focus.Mode, focus.TickSeq!.Value));
            Assert.Equal(waitedTick, store.PinnedLive?.TickSeq);
            code.WaitUntil(
                () =>
                {
                    var segment = code.Find($"[data-stmt-id='{statementId}']");
                    Assert.Equal("true", segment.GetAttribute("data-waited"));
                    Assert.Equal("10", segment.GetAttribute("data-waited-intensity"));
                    Assert.Equal(waitedFact.WaitMs.ToString(), segment.GetAttribute("data-waited-ms"));
                    Assert.NotEmpty(code.FindAll("[data-gutter]"));
                });
            Assert.True(run.TickSeq > waitedTick);

            await code.InvokeAsync(focus.ReturnToLatest);
            Assert.Null(store.PinnedLive);
            code.WaitUntil(
                () => Assert.Null(code.Find($"[data-stmt-id='{statementId}']").GetAttribute("data-waited")));

            _ = seekPolicy;
            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggerHost.StopAsync(ct);
        }
    }

    /// <summary>After the gate is removed, waits until it can be said that the statement ran without waiting (later executions do not wait).</summary>
    /// <remarks>
    /// A single thread runs the statement in order, and 1 execution is recorded in the order "hit → wait → fact of having waited". The fact of having waited is recorded before the hit of the next execution,
    /// so if a hit after some hit is visible and the fact of having waited is still before that hit, that execution did not wait.
    /// The hit and the fact of having waited are sent and read separately, so read after the hit 3 ahead is visible, not the next 1
    /// (1 for the fact of having waited arriving 1 tick late, and 1 for the tick being read).
    /// </remarks>
    private static async Task WaitUntilStatementRunsWithoutWaitingAsync(RunProjectState project, int statementId, CancellationToken ct)
    {
        var hitTicks = new List<ulong>();
        await TestWait.UntilAsync(
            () =>
            {
                var lastHit = project.LastHitSeqOfStatement(statementId);
                if (hitTicks.Count == 0 || hitTicks[^1] != lastHit)
                {
                    hitTicks.Add(lastHit);
                }

                return hitTicks.Count >= 4 && project.Waited[statementId].TickSeq < hitTicks[^4];
            },
            "statement ran without waiting after the gate was removed",
            ct);
    }
}
