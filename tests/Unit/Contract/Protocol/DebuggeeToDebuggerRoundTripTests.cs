using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.Runs;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Observation.Application.Conversion;
using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Messages.Encoding;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using ExecutionNode = RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes.ExecutionNode;
using DomainCompilationResult = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationResult;
using DomainCompilationStatus = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationStatus;
using ObservedVariableNode = RealtimeDebugger.Observation.Domain.Models.Trace.VariableNode;
using ObservedSourceLossKind = RealtimeDebugger.Observation.Domain.Models.Trace.ObservationLossKind;
using ObservedWaitEndReason = RealtimeDebugger.Observation.Domain.Models.Trace.WaitEndReason;
using StoppedThread = RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints.StoppedThread;
using ProtocolInspectStatus = RealtimeDebugger.Protocol.Messages.InspectResponseStatus;
using PublicInspectStatus = RealtimeDebugger.Observation.Public.Inspect.InspectResponseStatus;

namespace RealtimeDebugger.Tests.Unit.Contract.Protocol;

/// <summary>The round trip of the 5 kinds of debuggee → debugger message. Pins that the debuggee's conversion → the Envelope bytes → the debugger's receiving side reads the same meaning as the input.</summary>
/// <remarks>For enums, values with the same name on both sides count as "the same meaning", and every value of the producing side makes the round trip (a value added to only one side turns red here).</remarks>
public sealed class DebuggeeToDebuggerRoundTripTests
{
    private static readonly Guid ClientId = Guid.Parse("c0c0c0c0-0000-4000-8000-000000000001");
    private static readonly Guid RunId = Guid.Parse("aaaaaaaa-1111-4222-8333-444444444444");
    private static readonly Guid BuildA = Guid.Parse("b1b1b1b1-0000-4000-8000-00000000000a");
    private static readonly Guid BuildB = Guid.Parse("b2b2b2b2-0000-4000-8000-00000000000b");
    private const string KeyA = "src/Shop.Core";
    private const string KeyB = "src/Shop.Web";
    private const int StatementCount = 40;

    [Fact]
    public void ProcessRegistration_ShouldCarryRunIdentityAndOutlineMeta()
    {
        var startTime = DateTimeOffset.Parse("2026-09-28T10:02:03.456+09:00");
        var runIdentity = new RunIdentity(
            RunId,
            userLabel: "夜間の再現 #2",
            entryAssemblyName: "Shop.App",
            processId: int.MaxValue,
            processName: "Shop.App.Host",
            startTime);

        var decoded = EnvelopeWire.RoundTrip(
            ProcessRegistrationMessageConverter.Convert(runIdentity, "--mode \"slow path\" --count=3", "BUILD-HOST-01"));
        var process = ObservedProcessConverter.Convert(decoded, ClientId);
        var connected = ProcessEventArgsConverter.ConvertConnected(process);

        Assert.Equal(
            ((int?)int.MaxValue, "Shop.App.Host", startTime, "--mode \"slow path\" --count=3", "BUILD-HOST-01", RunId),
            (process.ProcessId, process.ProcessName, process.RunStartedAt, process.CommandLineArgs, process.MachineName, process.RunId));
        Assert.Equal(
            ("夜間の再現 #2", "Shop.App", ClientId),
            (process.UserLabel, process.EntryAssemblyName, process.WebSocketClientId));
        Assert.Equal(
            ((int?)int.MaxValue, "Shop.App.Host", "BUILD-HOST-01", startTime, RunId),
            (connected.ProcessId, connected.ProcessName, connected.MachineName, connected.RunStartedAt, connected.RunId));
    }

    /// <summary>A run whose pid cannot be read (WebAssembly) carries the pid as "absent" (it does not claim 0).</summary>
    [Fact]
    public void ProcessRegistration_ShouldCarryNoProcessId_WhenTheDebuggeeCannotReadIt()
    {
        var runIdentity = new RunIdentity(RunId, userLabel: null, entryAssemblyName: "Wasm.App", processId: null, processName: "Wasm.App", DateTimeOffset.UnixEpoch.AddDays(1));

        var decoded = EnvelopeWire.RoundTrip(ProcessRegistrationMessageConverter.Convert(runIdentity, string.Empty, "BROWSER"));

        Assert.False(decoded.HasProcessId);
        Assert.Null(ObservedProcessConverter.Convert(decoded, ClientId).ProcessId);
    }

    [Fact]
    public void ProjectRegistration_ShouldCarryBuildIdentityMapAndSourceSnapshot()
    {
        var map = InstrumentationMapFactory.Map(
            buildId: BuildA,
            projectStableKey: KeyA,
            projectName: "Shop.Core",
            projectAbsolutePath: @"D:\work\ショップ\src\Shop.Core");
        var archive = ProjectRegistrationMessages.Archive(new Dictionary<string, string> { ["Cart.cs"] = "class Cart { }" });
        var embeddedBuild = ProjectRuntimeStateFactory.EmbeddedBuildOf(map, archive);

        var decoded = EnvelopeWire.RoundTrip(ProjectRegistrationMessageConverter.Convert(new ProjectRuntimeState(map, embeddedBuild, _ => null)));
        var delivered = InstrumentationMapValidation.ReadRegistered(decoded.InstrumentationMapBytes);
        var project = ObservedProjectConverter.Convert(decoded, delivered, delivered.ProjectAbsolutePath, ObservedProcessBuilder.DefaultFlightRecorderRetention);

        Assert.Equal(
            (BuildA, "Shop.Core", map.ProjectAbsolutePath, KeyA),
            (project.BuildId, project.ProjectName, project.ProjectRootPath, project.ProjectStableKey));
        Assert.Equal(archive, decoded.SourceSnapshotBytes);
        Assert.Equal(SourceSnapshotStatus.Included, decoded.SourceSnapshotStatus);
    }

    [Fact]
    public void ProjectRegistration_ShouldSayNotEmbedded_WhenTheBuildHasNoSourceSnapshot()
    {
        var map = InstrumentationMapFactory.Map(buildId: BuildA, projectStableKey: KeyA);

        var decoded = EnvelopeWire.RoundTrip(ProjectRegistrationMessageConverter.Convert(new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null)));

        Assert.Equal((null, SourceSnapshotStatus.NotEmbedded), (decoded.SourceSnapshotBytes, decoded.SourceSnapshotStatus));
    }

    [Fact]
    public void ObservationTick_ShouldCarryActivityEventsStoppedThreadsAndLosses()
    {
        // The tick number is a value beyond 32 bits, and the time anchor is a value with a µs fraction (to catch lost digits and precision).
        const ulong tickSeq = 4_294_967_303;
        const long NodeId = 4_294_967_311;
        var timestamp = DateTimeOffset.Parse("2026-09-28T03:04:05.678Z");
        var anchorWallClock = DateTimeOffset.Parse("2026-09-28T03:04:05.678901Z");
        var anchorMonotonic = 1_000 * Stopwatch.Frequency;
        var anchor = new MonotonicTimeAnchor(anchorWallClock, anchorMonotonic);
        long SecondsBeforeAnchor(int seconds) => anchorMonotonic - (seconds * Stopwatch.Frequency);

        int[] executedA = [0, 31, 32, 39];
        int[] executedB = [5];
        var retries = new TraceValueNode("retries", "System.Int32", "2147483647", TraceValueKind.Primitive);
        // After the 2 Locals come 2 expression results: an expression that is a Locals variable itself (retries, which points to the same value as number 1 of Locals), and an evaluated expression.
        IReadOnlyList<TraceValueNode> variables = [TraceValueTree(), retries, retries, new TraceValueNode("order.Total", "System.Int32", "12", TraceValueKind.Primitive)];
        // Nodes are included by following the parents from the hit (parent first). The numbers are values beyond 32 bits (to catch lost digits)
        var parentNode = new ExecutionNode(ExecutionNode.Root, ProjectStateOf(BuildB), entryStatementId: 5, threadId: 1) { Id = NodeId - 1 };
        // The node of the hit is an iteration node. The iteration number is also a value beyond 32 bits
        const long Iteration = 4_294_967_299;
        var node = new ExecutionNode(parentNode, ProjectStateOf(BuildA), entryStatementId: 31, threadId: 1, Iteration) { Id = NodeId };
        var traceHits = new List<TraceHitRecord>
        {
            // The second is a hit outside any node, under a configuration that does not capture Locals (its values are only expression results).
            // The first tells the origin of its values by the boundary, and on the receiving side they are arranged differently.
            new TraceHitRecord(BuildA, statementId: 31, threadId: 1, SecondsBeforeAnchor(2), variables, localCount: 2, watchLocalIndexes: [1, CompiledTraceValueExpression.NotALocal]).WithExecutionNode(node),
            new TraceHitRecord(BuildB, statementId: 5, threadId: int.MaxValue, SecondsBeforeAnchor(1), [new TraceValueNode("count", "System.Int32", "-1", TraceValueKind.Primitive)], localCount: 0, localsNotRecorded: true),
        };

        // Trace events take their numbers in one sequence: 2 hits → start of an infinite wait (inside a node) → ends (one per reason; a thread waiting since an earlier tick) → start of a finite wait (outside any node)
        var buffer = new TraceEventBuffer();
        foreach (var hit in traceHits)
        {
            buffer.Append(TraceEventRecord.Hit(hit));
        }

        var infiniteStartSeq = buffer.Append(TraceEventRecord.WaitStart(BuildA, statementId: 32, threadId: 11, SecondsBeforeAnchor(4), Timeout.Infinite, node));
        var causes = Enum.GetValues<WaitEndCause>();
        foreach (var cause in causes)
        {
            buffer.Append(TraceEventRecord.WaitEnd(BuildA, statementId: 32, threadId: 13, SecondsBeforeAnchor(1), cause, waitedMilliseconds: int.MaxValue, limitMilliseconds: Timeout.Infinite, node));
        }

        var finiteStartSeq = buffer.Append(TraceEventRecord.WaitStart(BuildB, statementId: 5, threadId: 12, SecondsBeforeAnchor(3), limitMilliseconds: 1000, executionNode: null));
        var traceEvents = buffer.DrainAll().Records;
        List<StoppedThread> stoppedThreads =
        [
            new StoppedThread(BuildA, statementId: 32, threadId: 11, SecondsBeforeAnchor(4), Timeout.Infinite, infiniteStartSeq, node),
            new StoppedThread(BuildB, statementId: 5, threadId: 12, SecondsBeforeAnchor(3), limitMilliseconds: 1000, finiteStartSeq, executionNode: null),
        ];
        var lossWindow = new SourceLossWindow(
            new Dictionary<Guid, DroppedTraceEvents> { [BuildA] = new(3, firstSeq: finiteStartSeq + 1), [BuildB] = new(long.MaxValue, firstSeq: finiteStartSeq + 2) },
            new Dictionary<Guid, long> { [BuildA] = 1 },
            fromTickSeq: tickSeq - 13,
            toTickSeq: tickSeq);

        var message = ObservationTickMessageConverter.Convert(
            tickSeq,
            timestamp,
            anchor,
            [
                ObservationTickMessageConverter.ConvertProjectExecutionActivitySnapshot(BuildA, BitsOf(executedA)),
                ObservationTickMessageConverter.ConvertProjectExecutionActivitySnapshot(BuildB, BitsOf(executedB)),
            ],
            traceEvents,
            stoppedThreads,
            lossWindow);
        new ExecutionNodeSender().AppendNodesOf(tickSeq, traceEvents, stoppedThreads, message);
        var decoded = EnvelopeWire.RoundTrip(message);
        var received = ReceiveTick(decoded);

        Assert.Equal((tickSeq, timestamp), (received.TickSeq, received.Timestamp));
        Assert.Equal(executedA, received.ExecutedByBuild[BuildA]);
        Assert.Equal(executedB, received.ExecutedByBuild[BuildB]);

        // The sequence arrives still in number order
        Assert.Equal(traceEvents.Select(record => record.Seq), received.Events.Select(traceEvent => traceEvent.Seq));
        var hits = received.Events.OfType<TraceHitEntry>().ToList();
        Assert.Equal(2, hits.Count);
        Assert.Equal((BuildA, 31, 1, anchorWallClock.AddSeconds(-2)), (hits[0].BuildId, hits[0].StatementId, hits[0].ThreadId, hits[0].At));
        AssertSameNodes([variables[0], variables[1]], hits[0].Locals);
        AssertSameNodes([variables[2], variables[3]], hits[0].WatchExpressions);

        // An expression that is a Locals variable itself is sent by number, not by value, and on the receiving side it points to the same instance in Locals (no duplicate is held).
        var sentWatchExpressions = decoded.TraceEvents.First(traceEvent => traceEvent.StatementId == 31).Hit.WatchExpressions;
        Assert.Equal(
            [(WatchExpressionValue.ValueOneofCase.LocalIndex, 1), (WatchExpressionValue.ValueOneofCase.Node, 0)],
            sentWatchExpressions.Select(value => (value.ValueCase, value.LocalIndex)));
        Assert.Same(hits[0].Locals[1], hits[0].WatchExpressions[0]);
        Assert.Equal((BuildB, 5, int.MaxValue, anchorWallClock.AddSeconds(-1)), (hits[1].BuildId, hits[1].StatementId, hits[1].ThreadId, hits[1].At));
        Assert.Empty(hits[1].Locals);
        AssertSameNodes(traceHits[1].Variables, hits[1].WatchExpressions);
        Assert.Equal((false, true), (hits[0].LocalsNotRecorded, hits[1].LocalsNotRecorded));
        Assert.Equal((NodeId, 0L), (hits[0].ExecutionNodeId, hits[1].ExecutionNodeId));

        Assert.Equal(
            [new ExecutionNodeEntry(BuildB, NodeId - 1, 0, 5, 1), new ExecutionNodeEntry(BuildA, NodeId, NodeId - 1, 31, 1, Iteration)],
            received.ExecutionNodes);

        List<TraceEventEntry> expectedWaits = [new WaitStartEntry(BuildA, 32, 11, anchorWallClock.AddSeconds(-4), LimitMs: null, NodeId, infiniteStartSeq)];
        expectedWaits.AddRange(causes.Select((cause, index) => new WaitEndEntry(
            BuildA, 32, 13, anchorWallClock.AddSeconds(-1), Enum.Parse<ObservedWaitEndReason>(cause.ToString()), int.MaxValue, LimitMs: null, NodeId, infiniteStartSeq + 1 + (ulong)index)));
        expectedWaits.Add(new WaitStartEntry(BuildB, 5, 12, anchorWallClock.AddSeconds(-3), LimitMs: 1000, 0, finiteStartSeq));
        Assert.Equal(expectedWaits, received.Events.Where(traceEvent => traceEvent is not TraceHitEntry));

        // The held list becomes the held of the project (with each finite limit and start number)
        Assert.Equal(
            [(32, 11, NodeId, anchorWallClock.AddSeconds(-4), (int?)null, infiniteStartSeq)],
            HeldThreadsOf(received.HeldByBuild[BuildA]));
        Assert.Equal(
            [(5, 12, 0L, anchorWallClock.AddSeconds(-3), (int?)1000, finiteStartSeq)],
            HeldThreadsOf(received.HeldByBuild[BuildB]));

        Assert.Equal(
            [
                ObservationLossEntry.FromSource(BuildA, ObservedSourceLossKind.TraceEvent, tickSeq - 13, tickSeq, 3, finiteStartSeq + 1),
                ObservationLossEntry.FromSource(BuildB, ObservedSourceLossKind.TraceEvent, tickSeq - 13, tickSeq, long.MaxValue, finiteStartSeq + 2),
                ObservationLossEntry.FromSource(BuildA, ObservedSourceLossKind.Internal, tickSeq - 13, tickSeq, 1),
            ],
            received.Losses.OrderBy(loss => loss.Kind).ThenBy(loss => loss.BuildId));
    }

    private static IEnumerable<(int StatementId, int ThreadId, long NodeId, DateTimeOffset Since, int? LimitMs, ulong StartSeq)> HeldThreadsOf(
        IReadOnlyDictionary<int, HeldStatement> held)
        => held.Values.SelectMany(statement => statement.Threads.Select(thread =>
            (statement.StatementId, thread.ThreadId, thread.ExecutionNodeId, thread.Since, thread.LimitMs, thread.StartSeq)));

    [Fact]
    public void InspectResponse_ShouldCarryRequestEchoResultAndEveryStatus()
    {
        var request = new InspectRequestMessage { RequestId = "req-0001", BuildIdGuid = BuildA, StatementId = 39, Expression = "order.Lines[0]" };
        var accepted = DomainCompilationResult.Accepted(new CompiledTraceValueExpression(39, "order.Lines[0]", static _ => null, typeof(object)));
        var rejected = DomainCompilationResult.Rejected(39, "order.Lines[0]", DomainCompilationStatus.UnknownVariable, "Unknown variable 'order'.");
        var resultNode = TraceValueTree();
        var cases = new (InspectResponseMessage Produced, PublicInspectStatus Expected)[]
        {
            (InspectResponseMessageConverter.Convert(request, TraceValueInspectionResult.Success(accepted, resultNode, new RealtimeDebugger.Instrumentation.Domain.Models.TraceValues.TraceValueExtent(depth: 3, elements: 1000, chars: 65_536)), elapsedNanos: 1_234_567), PublicInspectStatus.Success),
            (InspectResponseMessageConverter.Convert(request, TraceValueInspectionResult.Success(rejected, result: null), elapsedNanos: 900), PublicInspectStatus.Success),
            (InspectResponseMessageConverter.Convert(request, TraceValueInspectionResult.CacheMiss("No captured value yet."), elapsedNanos: 900), PublicInspectStatus.CacheMiss),
            (InspectResponseMessageConverter.Convert(request, TraceValueInspectionResult.Error("Inspect failed."), elapsedNanos: 900), PublicInspectStatus.Error),
            (InspectFailureResponseFactory.ProjectRuntimeNotFound(request), PublicInspectStatus.ProjectRuntimeNotFound),
            (InspectFailureResponseFactory.EvaluationBusy(request, maxConcurrentEvaluations: 4), PublicInspectStatus.EvaluationBusy),
            (InspectFailureResponseFactory.EvaluationStartTimedOut(request, evaluationStartTimeoutMs: 250), PublicInspectStatus.EvaluationTimedOut),
            (InspectFailureResponseFactory.DispatchFailed(request, new InvalidOperationException("disposed")), PublicInspectStatus.Error),
            (InspectFailureResponseFactory.EvaluationFailed(request, new InvalidOperationException("boom")), PublicInspectStatus.Error),
        };

        // Every status the debuggee can return (except unspecified) makes the round trip, without exception.
        Assert.Equal(
            Enum.GetValues<ProtocolInspectStatus>().Where(status => status != ProtocolInspectStatus.Unspecified).Order(),
            cases.Select(item => item.Produced.Status).Distinct().Order());

        foreach (var (produced, expected) in cases)
        {
            var response = InspectResponseConverter.Convert(EnvelopeWire.RoundTrip(produced), RunId, BuildA, KeyA);

            Assert.Equal(
                ("req-0001", RunId, BuildA, KeyA, 39, "order.Lines[0]", expected, produced.ErrorSummary),
                (response.RequestId, response.RunId, response.BuildId, response.ProjectStableKey, response.StatementId, response.Expression, response.Status, response.ErrorSummary));
            if (produced.Status != ProtocolInspectStatus.Success)
            {
                Assert.NotEmpty(response.ErrorSummary);
            }
        }

        var success = InspectResponseConverter.Convert(EnvelopeWire.RoundTrip(cases[0].Produced), RunId, BuildA, KeyA);
        Assert.Equal((39, "order.Lines[0]", "Accepted", ""), CompilationOf(success.CompilationResult));
        AssertSameNode(resultNode, success.Result!);
        // The extent actually used is returned with its numbers filled in. A response that did not evaluate has none.
        Assert.Equal((3, 1000, 65_536), (success.Extent!.Depth, success.Extent.Elements, success.Extent.Chars));
        // Only a response that evaluated has the elapsed time (it arrives in nanoseconds and is exposed in microseconds).
        Assert.Equal(1_234, success.ElapsedMicros);
        Assert.All(cases.Skip(1), item => Assert.Null(InspectResponseConverter.Convert(EnvelopeWire.RoundTrip(item.Produced), RunId, BuildA, KeyA).ElapsedMicros));

        var rejectedResponse = InspectResponseConverter.Convert(EnvelopeWire.RoundTrip(cases[1].Produced), RunId, BuildA, KeyA);
        Assert.Equal((39, "order.Lines[0]", "UnknownVariable", "Unknown variable 'order'."), CompilationOf(rejectedResponse.CompilationResult));
        Assert.Null(rejectedResponse.Result);
    }

    [Fact]
    public void ObservationConfigurationAppliedReport_ShouldCarryRevisionAppliedTickAndEveryCompilationStatus()
    {
        const long revision = 9_007_199_254_740_993;
        const ulong appliedTickSeq = 18_446_744_073_709_551_557;
        var results = Enum.GetValues<DomainCompilationStatus>()
            .Select((status, index) => status == DomainCompilationStatus.Accepted
                ? DomainCompilationResult.Accepted(new CompiledTraceValueExpression(index, $"order.Field{index}", static _ => null, typeof(object)))
                : DomainCompilationResult.Rejected(index, $"order.Field{index}", status, $"rejected: {status}"))
            .ToList();
        var repository = new ProcessRepository();
        new ObservedProcessBuilder().WithRunId(RunId).WithWebSocketClientId(ClientId)
            .WithProject(BuildA, StatementCount, KeyA).WithProject(BuildB, StatementCount, KeyB).RegisterTo(repository);
        var configurationService = ObservationServiceFactory.CreateObservationConfigurationService(repository, out _);

        var decoded = EnvelopeWire.RoundTrip(ObservationConfigurationAppliedMessageConverter.Convert(BuildB, revision, appliedTickSeq, results));
        var report = configurationService.ResolveAppliedReport(decoded, ClientId);

        Assert.NotNull(report);
        Assert.Equal(
            (RunId, BuildB, KeyB, revision, appliedTickSeq),
            (report.RunId, report.BuildId, report.ProjectStableKey, report.Revision, report.AppliedTickSeq));
        Assert.Equal(
            results.Select(result => (result.StatementId, result.Expression, result.Status.ToString(), result.ErrorSummary)),
            report.WatchExpressionResults.Select(CompilationOf));
    }

    /// <summary>A value tree that has every value kind and every evaluation status as children, and further children under a non-public child.</summary>
    private static TraceValueNode TraceValueTree()
    {
        var kindChildren = Enum.GetValues<TraceValueKind>()
            .Select(kind => new TraceValueNode($"kind:{kind}", $"Shop.{kind}Value", $"summary of {kind}", kind));
        var statusChildren = Enum.GetValues<TraceValueEvaluationStatus>()
            .Select(status => new TraceValueNode($"status:{status}", "System.String", $"<{status}>", TraceValueKind.String, [], status));
        var nonPublic = new TraceValueNode("_lines", "System.Collections.Generic.List`1[Shop.Line]", "Count = 1", TraceValueKind.Object)
            .WithChildren([new TraceValueNode("[0]", "Shop.Line", "Line { Sku = A-1 }", TraceValueKind.Object)
                .WithChildren([new TraceValueNode("Sku", "System.String", "A-1", TraceValueKind.String)])])
            .AsNonPublic();
        var derivedOnly = new TraceValueNode("Discount", "System.Decimal", "0.1", TraceValueKind.Primitive).AsNeedingCast();
        // The sequence states (one per status; the count is both a value beyond 32 bits and absent), and the fields that say something was cut.
        var sequences = new[]
        {
            new TraceValueSequence(TraceValueSequenceStatus.NotTaken, 4_294_967_299, more: false),
            new TraceValueSequence(TraceValueSequenceStatus.Taken, count: null, more: true),
            new TraceValueSequence(TraceValueSequenceStatus.Threw, count: null, more: false, "InvalidOperationException after 3 elements"),
        }.Select(sequence => new TraceValueNode($"seq:{sequence.Status}", "Shop.Lines", "Count = 3", TraceValueKind.Object)
            .WithChildren([new TraceValueNode("ElementAt(0)", "Shop.Line", "Line", TraceValueKind.Object)])
            .WithSequence(sequence)
            .AsNodeLimited());
        var cutText = TraceValueNode.From("note", new string('n', 400), maxChars: 300);

        return new TraceValueNode("order", "Shop.Order", "Order #42", TraceValueKind.Object)
            .WithChildren([.. kindChildren, .. statusChildren, nonPublic, derivedOnly, .. sequences, cutText], "Shop.SaleOrder");
    }

    private static int[] BitsOf(int[] statementIds)
    {
        var flags = new StatementFlagBuffer(StatementCount);
        foreach (var statementId in statementIds)
        {
            flags.Set(statementId);
        }

        return flags.ToArray();
    }

    /// <summary>Passes the message through the debugger's receiving side (tick processing), and returns the values the callback saw, copied out of the callback.</summary>
    private static ReceivedTick ReceiveTick(ObservationTickMessage message)
    {
        var repository = new ProcessRepository();
        new ObservedProcessBuilder().WithRunId(RunId).WithWebSocketClientId(ClientId)
            .WithProject(MapOf(BuildA, KeyA)).WithProject(MapOf(BuildB, KeyB)).RegisterTo(repository);
        var processor = ObservationServiceFactory.CreateObservationTickProcessor(repository);
        var callback = new CapturingTickCallback();
        processor.SetObservationTickCallback(callback);

        processor.Process(ClientId, message);

        // Nodes are not in the tick update. Read them from the run's table (following the parents from the numbers that arrived).
        var executionNodes = repository.GetByWebSocketClientId(ClientId)!.ExecutionNodes
            .CollectWithAncestors(message.ExecutionNodes.Select(node => node.NodeId));
        return Assert.IsType<ReceivedTick>(callback.Received) with { ExecutionNodes = executionNodes };
    }

    private static ProjectRuntimeState ProjectStateOf(Guid buildId)
    {
        var map = MapOf(buildId, buildId == BuildA ? KeyA : KeyB);
        return new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null);
    }

    private static ProjectInstrumentationMap MapOf(Guid buildId, string projectStableKey)
        => InstrumentationMapFactory.Map(
            buildId: buildId,
            projectStableKey: projectStableKey,
            files: [InstrumentationMapFactory.File("Order.cs", [InstrumentationMapFactory.Method("Order.Place")])],
            statements: [.. Enumerable.Range(0, StatementCount).Select(_ => InstrumentationMapFactory.Statement())]);

    private static (int StatementId, string Expression, string Status, string ErrorSummary) CompilationOf(
        RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationResult? result)
    {
        Assert.NotNull(result);
        return (result.StatementId, result.Expression, result.Status.ToString(), result.ErrorSummary);
    }

    private static void AssertSameNodes(IReadOnlyList<TraceValueNode> expected, IReadOnlyList<ObservedVariableNode> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            AssertSameNode(expected[i], actual[i]);
        }
    }

    private static void AssertSameNode(TraceValueNode expected, ObservedVariableNode actual)
    {
        Assert.Equal(
            (expected.Name, expected.TypeName, expected.Summary, expected.Kind.ToString(), expected.EvaluationStatus.ToString(), expected.IsNonPublic, expected.ChildCastTypeName, expected.NeedsCast),
            (actual.Name, actual.TypeName, actual.Summary, actual.Kind.ToString(), actual.EvaluationStatus.ToString(), actual.IsNonPublic, actual.ChildCastTypeName, actual.NeedsCast));
        Assert.Equal(
            (expected.OriginalLength, expected.IsNodeLimited),
            (actual.OriginalLength, actual.IsNodeLimited));
        Assert.Equal(expected.Sequence == null, actual.Sequence == null);
        if (expected.Sequence != null)
        {
            Assert.Equal(
                (expected.Sequence.Status.ToString(), expected.Sequence.Count, expected.Sequence.More, expected.Sequence.Detail),
                (actual.Sequence!.Status.ToString(), actual.Sequence.Count, actual.Sequence.More, actual.Sequence.Detail));
        }
        AssertSameNodes(expected.Children, actual.Children);
    }

    private sealed record ReceivedTick(
        ulong TickSeq,
        DateTimeOffset Timestamp,
        IReadOnlyDictionary<Guid, int[]> ExecutedByBuild,
        IReadOnlyList<TraceEventEntry> Events,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<int, HeldStatement>> HeldByBuild,
        IReadOnlyList<ObservationLossEntry> Losses)
    {
        public IReadOnlyList<ExecutionNodeEntry> ExecutionNodes { get; init; } = [];
    }

    private sealed class CapturingTickCallback : IObservationTickCallback
    {
        public ReceivedTick? Received { get; private set; }

        public void OnObservationTick(ObservationTickUpdate observationTickUpdate)
        {
            var executedByBuild = observationTickUpdate.EnumerateProjectActivities().ToDictionary(
                activity => activity.BuildId,
                activity => activity.EnumerateStatements(fileIndex: 0)
                    .Where(statement => statement.LastHitSeq == observationTickUpdate.TickSeq)
                    .Select(statement => statement.StatementId)
                    .Order()
                    .ToArray());
            Received = new ReceivedTick(
                observationTickUpdate.TickSeq,
                observationTickUpdate.Timestamp,
                executedByBuild,
                observationTickUpdate.Events,
                observationTickUpdate.EnumerateProjectActivities().ToDictionary(activity => activity.BuildId, activity => activity.Held),
                observationTickUpdate.Losses);
        }
    }
}
