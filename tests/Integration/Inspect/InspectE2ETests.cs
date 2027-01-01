using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Tests.Integration.Support;
using InspectRequestMessage = RealtimeDebugger.Protocol.Messages.InspectRequestMessage;
using ProcessRegistrationMessage = RealtimeDebugger.Protocol.Messages.ProcessRegistrationMessage;
using TraceValueExpressionCompilationStatus = RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationStatus;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Tests.Integration.Inspect;

/// <summary>Verifies expression-based Inspect (one-shot evaluation, compile rejection, abandon on disconnect) with a real debuggee.</summary>
[Collection(DebuggeeIntegrationCollections.D)]
[Trait("Category", "Integration")]
public sealed class InspectE2ETests : DebuggerIntegrationTestBase
{
    /// <summary>
    /// Confirms, in one real debuggee session, that the representative results of expression evaluation (evaluated, unevaluable, compile rejected)
    /// come through to the debugger public API.
    /// </summary>
    /// <remarks>
    /// The unit tests (<c>TraceValueInspectionServiceTests</c> /
    /// <c>TraceValueExpressionEngineTests</c>) own the fine-grained semantics of each expression. This is the owner of the wiring and the representative results,
    /// so it groups the evaluations of the same payload TraceHit into 4 assertion blocks and keeps the debuggee launch to 1.
    /// </remarks>
    [Fact]
    public async Task InspectTraceValueAsync_ShouldReturnRepresentativeResults_ForEvaluatedUnevaluableAndRejectedExpressions()
    {
        var ct = TestContext.Current.CancellationToken;
        var callback = new RecordingObservationTickCallback();
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var (observedProcess, observedProject, payloadTraceHit) =
            await DebuggeeScenario.RegisterProcessAndCapturePayloadTraceHitAsync(Fixture.Client, handle, callback);

        // Observation Usage: the limit and the cycle counted by the real debuggee arrive as they are, and how far back it can seek is reported per project.
        var usage = observedProcess.CaptureUsage();
        Assert.NotNull(usage);
        Assert.Equal((4096L, 100_000L), (usage.TraceEvents.Limit, usage.Cycle.LimitMicros));
        Assert.Contains(usage.SeekBack, seekBack => seekBack.BuildId == observedProject.BuildId);

        await AssertEvaluatedExpressionsAsync(observedProcess, payloadTraceHit, ct);
        await AssertExtentAsync(observedProcess, payloadTraceHit, ct);
        await AssertUnevaluableExpressionsAsync(observedProcess, observedProject, payloadTraceHit, ct);
        await AssertRejectedExpressionsAsync(observedProcess, payloadTraceHit, ct);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    /// <summary>Expressions whose evaluation succeeds: multi-level members, a composite key indexer (new of the key type), null as a value.</summary>
    private async Task AssertEvaluatedExpressionsAsync(
        ObservedProcess observedProcess,
        RecordedTraceHit payloadTraceHit,
        CancellationToken ct)
    {
        var multiSegment = await InspectAsync(observedProcess, payloadTraceHit, "payload.Detail.Message", ct);
        Assert.Equal(InspectResponseStatus.Success, multiSegment.Status);
        Assert.NotNull(multiSegment.Result);
        Assert.Equal(VariableKind.String, multiSegment.Result.Kind);
        Assert.Equal("deep-hello-inspect", multiSegment.Result.Summary);
        // The response of an evaluation has the time the debuggee spent on evaluating and copying.
        Assert.NotNull(multiSegment.ElapsedMicros);

        var compositeKey = await InspectAsync(observedProcess, payloadTraceHit, "payload.Cells[new WorkloadApp.GridKey(1, 2)]", ct);
        Assert.Equal(InspectResponseStatus.Success, compositeKey.Status);
        Assert.NotNull(compositeKey.Result);
        Assert.Equal(VariableKind.String, compositeKey.Result.Kind);
        Assert.Equal("cell-1-2", compositeKey.Result.Summary);

        // The value is null (Ok + Null). Distinguished from "unevaluable" below
        var nullValue = await InspectAsync(observedProcess, payloadTraceHit, "payload.Note", ct);
        Assert.Equal(InspectResponseStatus.Success, nullValue.Status);
        Assert.NotNull(nullValue.Result);
        Assert.Equal(VariableKind.Null, nullValue.Result.Kind);
        Assert.Equal(EvaluationStatus.Ok, nullValue.Result.EvaluationStatus);
    }

    /// <summary>The Trace Value Extent reaches the debuggee, and the sequence elements, the sequence state and the extent used come back. The unit tests (<c>TraceValueExtentTests</c>) own the details.</summary>
    private async Task AssertExtentAsync(
        ObservedProcess observedProcess,
        RecordedTraceHit payloadTraceHit,
        CancellationToken ct)
    {
        // Nothing written: a sequence with a count lists its elements. An element of a dictionary with a composite key becomes an expression that points by position, and a pair of key and value.
        var listed = await InspectAsync(observedProcess, payloadTraceHit, "payload.Cells", ct);
        Assert.Equal(new TraceValueExtent(1, 100, 256), listed.Extent);
        Assert.Equal(new SequenceState(SequenceStatus.Taken, 1, More: false), listed.Result!.Sequence);
        Assert.Equal("Count = 1", listed.Result.Summary);
        var element = Assert.Single(listed.Result.Children);
        Assert.Equal("ElementAt(0)", element.Name);
        Assert.Equal("cell-1-2", element.Children.Single(child => child.Name == "Value").Summary);
        // With that expression, what is beyond the element can be read (there is no element that an expression cannot point to).
        var byPosition = await InspectAsync(observedProcess, payloadTraceHit, "payload.Cells.ElementAt(0).Value", ct);
        Assert.Equal("cell-1-2", byPosition.Result!.Summary);

        // elements 0: does not list the elements and copies the members (no children because depth is 0). The mark that it is a sequence and the count remain.
        var notTaken = await InspectAsync(observedProcess, payloadTraceHit, "payload.Cells", ct, new TraceValueExtent(Depth: 0, Elements: 0));
        Assert.Equal(new TraceValueExtent(0, 0, 256), notTaken.Extent);
        Assert.Equal(new SequenceState(SequenceStatus.NotTaken, 1, More: false), notTaken.Result!.Sequence);
        Assert.Empty(notTaken.Result.Children);

        // A sequence at an intermediate level is not enumerated.
        var parent = await InspectAsync(observedProcess, payloadTraceHit, "payload", ct);
        var cells = parent.Result!.Children.Single(child => child.Name == "Cells");
        Assert.Equal((SequenceStatus.NotTaken, "Count = 1"), (cells.Sequence!.Status, cells.Summary));
        Assert.Empty(cells.Children);

        // chars: cuts the string that the expression points to at the written number of characters, and tells the original length.
        var cut = await InspectAsync(observedProcess, payloadTraceHit, "payload.Detail.Message", ct, new TraceValueExtent(Chars: 4));
        Assert.Equal(("deep…", "deep-hello-inspect".Length), (cut.Result!.Summary, cut.Result.OriginalLength));

        // Out of range is rejected without being sent to the debuggee.
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => InspectAsync(observedProcess, payloadTraceHit, "payload.Cells", ct, new TraceValueExtent(Elements: 1001)));
    }

    /// <summary>Expressions that compile but cannot be evaluated: missing key, intermediate null, and a cache miss where there is no record at all.</summary>
    private async Task AssertUnevaluableExpressionsAsync(
        ObservedProcess observedProcess,
        ObservedProject observedProject,
        RecordedTraceHit payloadTraceHit,
        CancellationToken ct)
    {
        var keyMissing = await InspectAsync(observedProcess, payloadTraceHit, "payload.Cells[new WorkloadApp.GridKey(9, 9)]", ct);
        Assert.Equal(InspectResponseStatus.Success, keyMissing.Status);
        Assert.NotNull(keyMissing.CompilationResult);
        Assert.Equal(TraceValueExpressionCompilationStatus.Accepted, keyMissing.CompilationResult!.Status);
        Assert.NotNull(keyMissing.Result);
        Assert.Equal(EvaluationStatus.KeyNotFound, keyMissing.Result.EvaluationStatus);

        var intermediateNull = await InspectAsync(observedProcess, payloadTraceHit, "payload.Note.Length", ct);
        Assert.Equal(InspectResponseStatus.Success, intermediateNull.Status);
        Assert.NotNull(intermediateNull.Result);
        Assert.Equal(EvaluationStatus.IntermediateNull, intermediateNull.Result.EvaluationStatus);

        // Inspect on a statement whose Tracepoint is enabled but that has never had a TraceHit is a cache miss
        // (this test does not send the "delayed" command, so the statement that declares delayedValue stays without a hit).
        var neverHitStatementId = Enumerable.Range(0, observedProject.InstrumentationMap!.StatementMappings.Count)
            .First(id => observedProject.InstrumentationMap.StatementMappings[id].Locals.Any(v => v.Name == "delayedValue"));

        var cacheMiss = await Fixture.Client.InspectTraceValueAsync(
            observedProcess.RunId, observedProject.BuildId, neverHitStatementId,
            "delayedValue", cancellationToken: ct);
        Assert.Equal(InspectResponseStatus.CacheMiss, cacheMiss.Status);
        Assert.Null(cacheMiss.CompilationResult);
        Assert.Null(cacheMiss.Result);
    }

    /// <summary>Expressions rejected at the compile stage (parse error, unknown variable, missing method), and the results of method calls.</summary>
    private async Task AssertRejectedExpressionsAsync(
        ObservedProcess observedProcess,
        RecordedTraceHit payloadTraceHit,
        CancellationToken ct)
    {
        var parseError = await InspectAsync(observedProcess, payloadTraceHit, "payload..Message", ct);
        Assert.Equal(InspectResponseStatus.Success, parseError.Status);
        Assert.NotNull(parseError.CompilationResult);
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, parseError.CompilationResult!.Status);
        Assert.Null(parseError.Result);
        Assert.Null(parseError.ElapsedMicros);

        var unknownVariable = await InspectAsync(observedProcess, payloadTraceHit, "missingVariable.Count", ct);
        Assert.Equal(InspectResponseStatus.Success, unknownVariable.Status);
        Assert.NotNull(unknownVariable.CompilationResult);
        Assert.Equal(TraceValueExpressionCompilationStatus.UnknownVariable, unknownVariable.CompilationResult!.Status);
        Assert.Null(unknownVariable.Result);

        // A call to a missing method is rejected with a reason.
        var missingMethod = await InspectAsync(observedProcess, payloadTraceHit, "payload.Message.NoSuchMethod()", ct);
        Assert.Equal(InspectResponseStatus.Success, missingMethod.Status);
        Assert.NotNull(missingMethod.CompilationResult);
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, missingMethod.CompilationResult!.Status);
        Assert.Contains("No method 'NoSuchMethod' exists in type 'String'", missingMethod.CompilationResult.ErrorSummary);
        Assert.Null(missingMethod.Result);

        // A method call runs inside the debuggee, and the result returns as a value (instance, static, and one that returns no value).
        var message = await InspectAsync(observedProcess, payloadTraceHit, "payload.Message", ct);
        var methodCall = await InspectAsync(observedProcess, payloadTraceHit, "payload.Message.Trim().ToUpperInvariant()", ct);
        Assert.Equal(TraceValueExpressionCompilationStatus.Accepted, methodCall.CompilationResult!.Status);
        Assert.Equal(VariableKind.String, methodCall.Result!.Kind);
        Assert.Equal(message.Result!.Summary.Trim().ToUpperInvariant(), methodCall.Result.Summary);

        var staticCall = await InspectAsync(observedProcess, payloadTraceHit, "System.Math.Max(payload.Message.Length, -1)", ct);
        Assert.Equal(TraceValueExpressionCompilationStatus.Accepted, staticCall.CompilationResult!.Status);
        Assert.Equal(message.Result.Summary.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), staticCall.Result!.Summary);

        var voidCall = await InspectAsync(observedProcess, payloadTraceHit, "System.GC.KeepAlive(payload)", ct);
        Assert.Equal(TraceValueExpressionCompilationStatus.Accepted, voidCall.CompilationResult!.Status);
        Assert.Equal(VariableKind.Void, voidCall.Result!.Kind);
        Assert.Equal("System.Void", voidCall.Result.TypeName);
        Assert.Equal(string.Empty, voidCall.Result.Summary);
        Assert.Equal(EvaluationStatus.Ok, voidCall.Result.EvaluationStatus);

        // Lambdas and Enumerable (extension form): count, select, follow what is beyond an element. Numbers is 0 to 249.
        var counted = await InspectAsync(observedProcess, payloadTraceHit, "payload.Collections.Numbers.Count(n => n % 2 == 0)", ct);
        Assert.Equal(TraceValueExpressionCompilationStatus.Accepted, counted.CompilationResult!.Status);
        Assert.Equal("125", counted.Result!.Summary);

        var filtered = await InspectAsync(
            observedProcess, payloadTraceHit, "payload.Collections.Numbers.Where(n => n > 240).Select(n => n * 2)", ct, new TraceValueExtent(Elements: 3));
        Assert.Equal(SequenceStatus.Taken, filtered.Result!.Sequence!.Status);
        Assert.True(filtered.Result.Sequence.More);
        Assert.Equal(["482", "484", "486"], filtered.Result.Children.Select(child => child.Summary));

        var third = await InspectAsync(observedProcess, payloadTraceHit, "payload.Collections.Evens.ElementAt(2)", ct);
        Assert.Equal("4", third.Result!.Summary);

        // Step Limit: an evaluation that exceeds it is stepLimitReached, and the partial count is not given as the answer. Raising the limit gives the answer. What can be obtained by count or index is not counted.
        var stopped = await InspectAsync(observedProcess, payloadTraceHit, "payload.Collections.Numbers.Count(n => n >= 0)", ct, steps: 100);
        Assert.Equal(EvaluationStatus.StepLimitReached, stopped.Result!.EvaluationStatus);
        Assert.StartsWith("<step limit reached> The expression walked more than 100 elements", stopped.Result.Summary);
        var raised = await InspectAsync(observedProcess, payloadTraceHit, "payload.Collections.Numbers.Count(n => n >= 0)", ct, steps: 250);
        Assert.Equal((EvaluationStatus.Ok, "250"), (raised.Result!.EvaluationStatus, raised.Result.Summary));
        var byCount = await InspectAsync(observedProcess, payloadTraceHit, "payload.Collections.Numbers.Count()", ct, steps: 1);
        Assert.Equal((EvaluationStatus.Ok, "250"), (byCount.Result!.EvaluationStatus, byCount.Result.Summary));

        // If it is exceeded while copying a sequence, what was taken is kept and the reason is told.
        var cutShort = await InspectAsync(
            observedProcess, payloadTraceHit, "payload.Collections.Numbers.Where(n => n % 100 == 0)", ct, new TraceValueExtent(Elements: 10), steps: 150);
        Assert.Equal(SequenceStatus.Threw, cutShort.Result!.Sequence!.Status);
        Assert.Equal("step limit 150 reached after 2 elements", cutShort.Result.Sequence.Detail);
        Assert.Equal(["0", "100"], cutShort.Result.Children.Select(child => child.Summary));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => InspectAsync(observedProcess, payloadTraceHit, "payload.Message", ct, steps: 1_000_001));

        // Assignment: rewrites what the index points to, and the value of the expression is the assigned value. Reading it again in the same expression shows the written value (payload is recreated on every hit).
        var assigned = await InspectAsync(
            observedProcess, payloadTraceHit,
            "(payload.Cells[new WorkloadApp.GridKey(7, 7)] = \"written\") + \":\" + payload.Cells[new WorkloadApp.GridKey(7, 7)] + \":\" + payload.Cells.Count", ct);
        Assert.Equal(TraceValueExpressionCompilationStatus.Accepted, assigned.CompilationResult!.Status);
        Assert.Equal("written:written:2", assigned.Result!.Summary);

        // An assignment to a local variable is rejected with a reason (what the expression sees is the copy from the time of the hit).
        var local = await InspectAsync(observedProcess, payloadTraceHit, "payload = null", ct);
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, local.CompilationResult!.Status);
        Assert.Contains("'payload' cannot be assigned", local.CompilationResult.ErrorSummary);
    }

    private Task<InspectResponse> InspectAsync(
        ObservedProcess observedProcess,
        RecordedTraceHit payloadTraceHit,
        string expression,
        CancellationToken ct,
        TraceValueExtent? extent = null,
        int? steps = null)
        => Fixture.Client.InspectTraceValueAsync(
            observedProcess.RunId, payloadTraceHit.BuildId, payloadTraceHit.StatementId,
            expression, extent, steps, ct);

    [Fact]
    public async Task InspectTraceValueAsync_ShouldCompleteWithDisconnected_WhenDebuggeeProcessDisconnects()
    {
        // The real debuggee method (a race between the kill and the response) becomes flaky when the response arrives first,
        // so this verifies with the direct broker method, where the test itself plays the debuggee
        // and deterministically creates the state "received the request but does not respond" (for the methods see testing.md「選び方の規則」).
        const int port = TestPorts.InspectAbandonOnDisconnect;
        const int processId = 910003;
        var runId = Guid.NewGuid();
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = port });
        await host.StartAsync(TestContext.Current.CancellationToken);

        var inspectRequestReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var debuggee = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await using (debuggee)
        {
            debuggee.RegisterAsyncHandler<InspectRequestMessage>((_, _) =>
            {
                inspectRequestReceived.TrySetResult();
                return Task.CompletedTask;
            });
            await debuggee.StartAsync(TestPorts.WebSocketUrl(port), TestContext.Current.CancellationToken);
            await debuggee.EnqueueAsync(
                new ProcessRegistrationMessage
                {
                    ProcessId = processId,
                    ProcessName = "InspectAbandonTestProcess",
                    RunStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    CommandLineArgs = string.Empty,
                    MachineName = "TestMachine",
                    RunIdGuid = runId
                },
                TestContext.Current.CancellationToken);
            await TestWait.UntilAsync(
                () => host.GetProcesses().Any(process => process.ProcessId == processId),
                "fake debuggee registration received",
                TestContext.Current.CancellationToken);

            // Inspect names its target by run id + BuildId, so a project (a minimal Instrumentation Map) is registered for the fake debuggee too.
            var map = new ProjectInstrumentationMap
            {
                BuildId = Guid.NewGuid(),
                ProjectName = "InspectAbandonTestProject",
                ProjectStableKey = "tests/debuggees/InspectAbandonTestProject",
                ProjectAbsolutePath = Path.GetTempPath(),
                FileMappings = [InstrumentationMapFactory.File("Abandon.cs", [InstrumentationMapFactory.Method("Abandon.Run()", 0)])],
                StatementMappings = [InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 1, endLine: 1)],
                StaticTypes = [],
                LoopMappings = [],
                LoopUnanalyzedEntryStatementIds = []
            };
            await debuggee.EnqueueAsync(ProjectRegistrationMessages.From(map), TestContext.Current.CancellationToken);
            await TestWait.UntilAsync(
                () => host.GetProcesses().FirstOrDefault(process => process.ProcessId == processId)?.Projects.Count ?? 0,
                count => count > 0,
                "fake debuggee project registration received",
                TestContext.Current.CancellationToken);

            using var inspectTimeout = new CancellationTokenSource(TestTimeouts.Condition);
            var inspectTask = host.InspectTraceValueAsync(
                runId,
                buildId: map.BuildId,
                statementId: 0,
                expression: "irrelevant",
                cancellationToken: inspectTimeout.Token);

            // Disconnect after confirming that the debuggee received the request (= it became pending).
            // The debuggee role returns no response, so there is no race where the response arrives first and the abandon does not happen
            await inspectRequestReceived.Task.WaitAsync(TestTimeouts.Condition, TestContext.Current.CancellationToken);
            await debuggee.DisposeAsync();

            // A disconnect before the response completes with a Disconnected response, not an exception (the run existed, so it does not say RunNotFound; HTTP / UI use the same classification).
            var response = await inspectTask;
            Assert.Equal(InspectResponseStatus.Disconnected, response.Status);
            Assert.Equal(runId, response.RunId);
        }
    }
}
