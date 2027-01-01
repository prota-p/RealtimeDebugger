using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Tests.Integration.Support;
using System.Collections.Concurrent;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;

namespace RealtimeDebugger.Tests.Integration.Trace;

/// <summary>Verifies Watch Expression configuration (expression evaluation, compile feedback, evaluation results in the <c>WatchExpressions</c> of a TraceHit) with a real debuggee.</summary>
[Collection(DebuggeeIntegrationCollections.C)]
[Trait("Category", "Integration")]
public sealed class WatchExpressionStreamTests : DebuggerIntegrationTestBase
{
    private const string MultiSegmentExpression = "payload.Detail.Message";
    private const string CompositeKeyExpression = "payload.Cells[new WorkloadApp.GridKey(1, 2)]";
    private const string IntermediateNullExpression = "payload.Note.Length";
    private const string UnknownVariableExpression = "missingVariable.Count";

    /// <summary>
    /// Checks, in 1 real debuggee session, that both the root watch (no expression) and the expression-based watch
    /// work through configuration → compile → reflection in the next TraceHit.
    /// </summary>
    /// <remarks>
    /// Both have the same setup "until the statement that captures payload is identified", and the configuration is a full replacement, so
    /// they can run serially. To keep the failure location, each stage is split into its own assertion helper.
    /// </remarks>
    [Fact]
    public async Task WatchExpressionObservationConfiguration_ShouldStreamRootChildren_ThenEvaluatedExpressions()
    {
        var ct = TestContext.Current.CancellationToken;
        var callback = new RecordingObservationTickCallback();
        Fixture.Client.ObservationTickReceived += callback.OnObservationTick;

        var feedbacks = new ConcurrentQueue<ObservationConfigurationAppliedReport>();
        Fixture.Client.ObservationConfigurationAppliedReported += feedbacks.Enqueue;

        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();

        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var observedProject = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(
            observedProcess, "WorkloadApp", ct);

        var revision = await DebuggeeScenario.EnableAllTracepointsAsync(Fixture.Client, observedProject, ct);

        var payloadTraceHit = await CapturePayloadTraceHitAsync(handle, observedProcess, observedProject, revision, callback, ct);

        await AssertRootWatchExpressionStreamsChildrenAsync(handle, observedProcess, observedProject, callback, payloadTraceHit, ct);
        await AssertWatchExpressionsEvaluateAndFeedBackAsync(
            handle, observedProcess, observedProject, callback, feedbacks, payloadTraceHit, ct);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    /// <summary>Waits by the Applied Report until the placed revision has taken effect, then sends trace only once, and waits for the first TraceHit that captured "payload" as an object.</summary>
    private async Task<RecordedTraceHit> CapturePayloadTraceHitAsync(
        DebuggeeProcessHandle handle,
        ObservedProcess observedProcess,
        ObservedProject observedProject,
        long revision,
        RecordingObservationTickCallback callback,
        CancellationToken ct)
    {
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, revision, ct);
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Trace);

        RecordedTraceHit? payloadTraceHit = null;
        await TestWait.UntilAsync(
            () =>
            {
                payloadTraceHit = callback.TraceHits.FirstOrDefault(traceHit =>
                    traceHit.BuildId == observedProject.BuildId
                    && traceHit.Locals.Any(variable =>
                        variable.Name == "payload" && variable.Kind == VariableKind.Object));
                return payloadTraceHit != null;
            },
            "TraceHit containing object variable 'payload' received",
            ct);

        return payloadTraceHit!;
    }

    /// <summary>Watch Expression without an expression (root): expansion by one-shot Inspect, and reflection of children in the next TraceHit.</summary>
    private async Task AssertRootWatchExpressionStreamsChildrenAsync(
        DebuggeeProcessHandle handle,
        ObservedProcess observedProcess,
        ObservedProject observedProject,
        RecordingObservationTickCallback callback,
        RecordedTraceHit payloadTraceHit,
        CancellationToken ct)
    {
        var initialPayload = Assert.Single(payloadTraceHit.Locals, variable => variable.Name == "payload");
        Assert.Equal(VariableKind.Object, initialPayload.Kind);
        Assert.Empty(initialPayload.Children);

        // One-shot Inspect on the latest instance cached at the TraceHit
        var response = await Fixture.Client.InspectTraceValueAsync(
            observedProcess.RunId,
            observedProject.BuildId,
            payloadTraceHit.StatementId,
            "payload",
            cancellationToken: ct);

        Assert.Equal(InspectResponseStatus.Success, response.Status);
        Assert.Equal("payload", response.Expression);
        Assert.Equal(observedProcess.RunId, response.RunId);
        Assert.Equal(observedProject.ProjectStableKey, response.ProjectStableKey);
        Assert.Equal(payloadTraceHit.StatementId, response.StatementId);
        Assert.NotNull(response.Result);
        Assert.Equal("payload", response.Result.Name);

        var countChild = Assert.Single(response.Result.Children, child => child.Name == "Count");
        Assert.Equal(VariableKind.Primitive, countChild.Kind);
        Assert.Equal("42", countChild.Summary);

        var messageChild = Assert.Single(response.Result.Children, child => child.Name == "Message");
        Assert.Equal(VariableKind.String, messageChild.Kind);
        Assert.Equal("hello-inspect", messageChild.Summary);

        var noteChild = Assert.Single(response.Result.Children, child => child.Name == "Note");
        Assert.Equal(VariableKind.Null, noteChild.Kind);
        Assert.Equal("null", noteChild.Summary);

        // The expression goes on the row that records the statement. Add it to the row of that statement in the `default` set, which records all statements.
        var added = await Fixture.Client.UpdateObservationSetRowAsync(
            ObservationSet.DefaultId,
            observedProject.ProjectStableKey,
            payloadTraceHit.StatementId,
            row => row! with { Trace = TraceIntent.Of([.. row.Expressions, "payload"]) },
            ct);
        Assert.True(added.IsAccepted);

        var watchedTraceHit = await WaitForNextTraceHitAsync(
            handle,
            observedProcess,
            added.Revision,
            callback,
            payloadTraceHit,
            traceHit => traceHit.WatchExpressions.Any(variable => variable.Name == "payload"),
            "TraceHit reflecting watch expression configuration received",
            ct);

        // The payload of Locals and the evaluation result of the expression "payload" are in separate sequences. The expression is the Locals variable itself, so
        // the value arrives as a number, and at the receiver points at the same instance in Locals. Both are only a summary, and members are not read (Inspect is what opens them).
        var depthZeroPayload = Assert.Single(watchedTraceHit.Locals, variable => variable.Name == "payload");
        Assert.Empty(depthZeroPayload.Children);
        Assert.Equal(VariableKind.Object, depthZeroPayload.Kind);

        var watchedPayload = Assert.Single(watchedTraceHit.WatchExpressions, variable => variable.Name == "payload");
        Assert.Equal(EvaluationStatus.Ok, watchedPayload.EvaluationStatus);
        Assert.Same(depthZeroPayload, watchedPayload);
    }

    /// <summary>Expression-based Watch Expression: compile feedback (3 accepted, 1 rejected), and reflection of the evaluation results in the next TraceHit.</summary>
    private async Task AssertWatchExpressionsEvaluateAndFeedBackAsync(
        DebuggeeProcessHandle handle,
        ObservedProcess observedProcess,
        ObservedProject observedProject,
        RecordingObservationTickCallback callback,
        ConcurrentQueue<ObservationConfigurationAppliedReport> feedbacks,
        RecordedTraceHit payloadTraceHit,
        CancellationToken ct)
    {
        var statementId = payloadTraceHit.StatementId;

        // Configure a multi-segment expression, a composite key indexer expression, an intermediate null expression and an invalid expression (a variable that does not exist) at once (full replacement).
        var replaced = await Fixture.Client.UpdateObservationSetRowAsync(
            ObservationSet.DefaultId,
            observedProject.ProjectStableKey,
            statementId,
            row => row! with { Trace = TraceIntent.Of(MultiSegmentExpression, CompositeKeyExpression, IntermediateNullExpression, UnknownVariableExpression) },
            ct);
        Assert.True(replaced.IsAccepted);

        // Compile feedback: 3 accepted and 1 rejected (UnknownVariable) return asynchronously.
        IReadOnlyList<TraceValueExpressionCompilationResult>? results = null;
        await TestWait.UntilAsync(
            () =>
            {
                results = feedbacks
                    .Where(feedback => feedback.RunId == observedProcess.RunId
                        && feedback.BuildId == observedProject.BuildId)
                    .SelectMany(feedback => feedback.WatchExpressionResults)
                    .Where(result => result.Expression != "payload")
                    .ToList();
                return results.Count;
            },
            count => count >= 4,
            "ObservationConfigurationAppliedReport covering all 4 entries received",
            ct);

        Assert.Equal(TraceValueExpressionCompilationStatus.Accepted, Assert.Single(results!, r => r.Expression == MultiSegmentExpression).Status);
        Assert.Equal(TraceValueExpressionCompilationStatus.Accepted, Assert.Single(results!, r => r.Expression == CompositeKeyExpression).Status);
        Assert.Equal(TraceValueExpressionCompilationStatus.Accepted, Assert.Single(results!, r => r.Expression == IntermediateNullExpression).Status);
        var rejected = Assert.Single(results!, r => r.Expression == UnknownVariableExpression);
        Assert.NotEqual(TraceValueExpressionCompilationStatus.Accepted, rejected.Status);
        Assert.False(string.IsNullOrEmpty(rejected.ErrorSummary));

        // The evaluation result nodes of the accepted expressions line up in the next and later TraceHits.
        var watchedTraceHit = await WaitForNextTraceHitAsync(
            handle,
            observedProcess,
            replaced.Revision,
            callback,
            payloadTraceHit,
            traceHit => traceHit.StatementId == statementId
                && traceHit.WatchExpressions.Any(variable => variable.Name == MultiSegmentExpression),
            "TraceHit reflecting watch expression configuration received",
            ct);

        var multiSegment = Assert.Single(watchedTraceHit.WatchExpressions, variable => variable.Name == MultiSegmentExpression);
        Assert.Equal(EvaluationStatus.Ok, multiSegment.EvaluationStatus);
        Assert.Equal("deep-hello-inspect", multiSegment.Summary);

        var compositeKey = Assert.Single(watchedTraceHit.WatchExpressions, variable => variable.Name == CompositeKeyExpression);
        Assert.Equal(EvaluationStatus.Ok, compositeKey.EvaluationStatus);
        Assert.Equal("cell-1-2", compositeKey.Summary);

        // "Intermediate null" is on the stream with a cannot-evaluate status, distinguished from "the value is null (Ok + Null)".
        var intermediateNull = Assert.Single(watchedTraceHit.WatchExpressions, variable => variable.Name == IntermediateNullExpression);
        Assert.Equal(EvaluationStatus.IntermediateNull, intermediateNull.EvaluationStatus);

        // A rejected expression does not appear on the stream.
        Assert.DoesNotContain(watchedTraceHit.WatchExpressions, variable => variable.Name == UnknownVariableExpression);
    }

    /// <summary>Waits by the Applied Report until the placed revision (<paramref name="revision"/>) has taken effect, then sends trace only once, and waits for a TraceHit that meets the condition (at a tick after the baseline hit).</summary>
    private async Task<RecordedTraceHit> WaitForNextTraceHitAsync(
        DebuggeeProcessHandle handle,
        ObservedProcess observedProcess,
        long revision,
        RecordingObservationTickCallback callback,
        RecordedTraceHit baseline,
        Func<RecordedTraceHit, bool> predicate,
        string description,
        CancellationToken ct)
    {
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, revision, ct);
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Trace);

        RecordedTraceHit? matched = null;
        await TestWait.UntilAsync(
            () =>
            {
                matched = callback.TraceHits.FirstOrDefault(traceHit =>
                    traceHit.BuildId == baseline.BuildId
                    && traceHit.TickSeq > baseline.TickSeq
                    && predicate(traceHit));
                return matched != null;
            },
            description,
            ct);

        return matched!;
    }

    [Fact]
    public async Task DelayedAssignment_ShouldChangeLocals_BetweenBeforeAndAfterAssignment()
    {
        var callback = new RecordingObservationTickCallback();
        Fixture.Client.ObservationTickReceived += callback.OnObservationTick;

        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();

        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(
            Fixture.Client,
            handle.ProcessId);
        var observedProject = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(
            observedProcess,
            "WorkloadApp",
            TestContext.Current.CancellationToken);

        var revision = await DebuggeeScenario.EnableAllTracepointsAsync(
            Fixture.Client, observedProject, TestContext.Current.CancellationToken);

        // From the InstrumentationMap, identify "the statements that capture delayedValue" and "the statement right after the declaration (unassigned)"
        var mappings = observedProject.InstrumentationMap!.StatementMappings;
        var capturedStatementIds = Enumerable.Range(0, mappings.Count)
            .Where(id => mappings[id].Locals.Any(v => v.Name == "delayedValue"))
            .ToHashSet();
        Assert.NotEmpty(capturedStatementIds);

        // Wait by the Applied Report until it takes effect, then send delayed only once (the statements before and after the assignment both run in that one time)
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, revision, TestContext.Current.CancellationToken);
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Delayed);

        RecordedTraceHit? beforeAssignmentHit = null;
        RecordedTraceHit? afterAssignmentHit = null;
        await TestWait.UntilAsync(
            () =>
            {
                var hits = callback.TraceHits
                    .Where(hit => hit.BuildId == observedProject.BuildId)
                    .ToList();

                // After the assignment: a TraceHit that contains delayedValue
                afterAssignmentHit ??= hits.FirstOrDefault(hit =>
                    hit.Locals.Any(v => v.Name == "delayedValue"));

                // Before the assignment: among the statements the map declares as not containing delayedValue in Locals,
                // the one executed just before the after-assignment statement in the same method (the WriteLine of BeforeDelayedAssignment)
                if (afterAssignmentHit != null)
                {
                    beforeAssignmentHit ??= hits.FirstOrDefault(hit =>
                        hit.StatementId == afterAssignmentHit.StatementId - 2
                        && !capturedStatementIds.Contains(hit.StatementId));
                }

                return beforeAssignmentHit != null && afterAssignmentHit != null;
            },
            "TraceHits before and after the delayed assignment received",
            TestContext.Current.CancellationToken);

        Assert.DoesNotContain(beforeAssignmentHit!.Locals, v => v.Name == "delayedValue");

        var delayedVariable = Assert.Single(afterAssignmentHit!.Locals, v => v.Name == "delayedValue");
        Assert.Equal("123", delayedVariable.Summary);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }
}
