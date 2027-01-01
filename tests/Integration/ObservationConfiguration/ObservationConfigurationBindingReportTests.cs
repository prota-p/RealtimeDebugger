using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Tests.Integration.Support;
using System.Collections.Concurrent;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;

namespace RealtimeDebugger.Tests.Integration.ObservationConfiguration;

// Uses a broker and a minimal map of 2 statements, to create an out-of-range statementId deterministically.
[Trait("Category", "Integration")]
public sealed class ObservationConfigurationBindingReportTests
{
    /// <summary>Looks up the connected run from the OS pid of the debuggee that the test knows (Run Summary metadata). The identifier in the public API is the run id.</summary>
    private static ObservedProcess? ProcessOf(DebuggerHost host, int processId)
        => host.GetProcesses().FirstOrDefault(process => process.ProcessId == processId);

    private const int ProcessId = 910006;
    private const string ProjectStableKey = "tests/debuggees/ReportProject";
    private static readonly Guid BuildId = Guid.Parse("7a2c9d41-8b3e-4f6a-9c1d-5e7f8a9b0c02");

    [Fact]
    public async Task StaleStatementId_ShouldBeReportedUnbound_WhileValidEntriesAreBound()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.ObservationConfigurationBindingReport });
        var reports = new ConcurrentQueue<ObservationConfigurationBindingReport>();
        host.ObservationConfigurationBindingReported += reports.Enqueue;
        await host.StartAsync(ct);

        await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        var configurations = new ConcurrentQueue<ObservationConfigurationMessage>();
        session.RegisterAsyncHandler<ObservationConfigurationMessage>((message, _) =>
        {
            configurations.Enqueue(message);
            return Task.CompletedTask;
        });
        await ConnectAndRegisterAsync(session, host, ct);

        // An anchor cannot be added to a row whose number is outside the Map, so the side that places it supplies one.
        var acceptance = await host.PutObservationSetAsync(
            Default(Row(ProjectStableKey, 0).On(MinimalMap), Row(ProjectStableKey, 9).On(MinimalMap)),
            ct);
        // The Acceptance Result also carries, synchronously, the same judgment for the connected build.
        Assert.True(acceptance.IsAccepted);
        Assert.Equal(1, acceptance.Revision);
        Assert.Single(acceptance.BindingReports, r => r.ObservationConfigurationKind == ObservationConfigurationKind.Tracepoint && r.BuildId == BuildId);

        await TestWait.UntilAsync(
            () => configurations.Count,
            count => count == 1,
            "Tracepoint configuration containing a stale entry delivered",
            ct);
        var snapshot = Assert.Single(configurations.Single().ProjectSnapshots);
        Assert.Equal(BuildId, snapshot.BuildIdGuid);
        Assert.Equal([0b1], snapshot.EnabledTracepointBits);

        await TestWait.UntilAsync(
            () => reports.Any(r => r.ObservationConfigurationKind == ObservationConfigurationKind.Tracepoint),
            "Tracepoint ObservationConfigurationBindingReport raised",
            ct);
        var report = reports.Single(r => r.ObservationConfigurationKind == ObservationConfigurationKind.Tracepoint);
        Assert.Equal(1, report.Revision);
        Assert.Equal(ProjectStableKey, report.ProjectStableKey);
        Assert.Equal(BuildId, report.BuildId);

        var live = Assert.Single(report.EntryResults, result => result.StatementId == 0);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, live.Status);
        Assert.Null(live.Reason);

        var stale = Assert.Single(report.EntryResults, result => result.StatementId == 9);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, stale.Status);
        Assert.False(string.IsNullOrEmpty(stale.Reason));
    }

    /// <summary>Only the expressions of the rows of the current set are sent. Switching the current set replaces them with the expressions of the new set, and the report also has an entry for each expression of a row.</summary>
    [Fact]
    public async Task WatchExpressions_ShouldFollowTheCurrentSet()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.ObservationConfigurationBindingReport });
        var reports = new ConcurrentQueue<ObservationConfigurationBindingReport>();
        host.ObservationConfigurationBindingReported += reports.Enqueue;
        await host.StartAsync(ct);

        await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        var configurations = new ConcurrentQueue<ObservationConfigurationMessage>();
        session.RegisterAsyncHandler<ObservationConfigurationMessage>((message, _) =>
        {
            configurations.Enqueue(message);
            return Task.CompletedTask;
        });
        await ConnectAndRegisterAsync(session, host, ct);

        await host.PutObservationSetAsync(Set("order-flow", Row(ProjectStableKey, 1, "payload.Count", "payload.Message").On(MinimalMap)), ct);
        await host.PutObservationSetAsync(Set("ai-probe", Row(ProjectStableKey, 1, "payload.Count").On(MinimalMap)), ct);
        // The current set (default) is empty, so neither expression is sent yet.
        Assert.All(configurations, message => Assert.All(message.ProjectSnapshots, snapshot => Assert.Empty(snapshot.WatchExpressions)));

        var current = await host.SetCurrentObservationSetAsync("order-flow", ct);
        Assert.True(current.IsAccepted);

        (int, string)[] orderFlow = [(1, "payload.Count"), (1, "payload.Message")];
        await TestWait.UntilAsync(
            () => configurations.Any(message => message.ProjectSnapshots.SelectMany(snapshot => snapshot.WatchExpressions).Select(entry => (entry.StatementId, entry.Expression)).SequenceEqual(orderFlow)),
            "Watch Expression configuration of the current set delivered",
            ct);
        await TestWait.UntilAsync(
            () => reports.Any(r => r.ObservationConfigurationKind == ObservationConfigurationKind.WatchExpression && r.Revision == current.Revision),
            "WatchExpression ObservationConfigurationBindingReport of the current set raised",
            ct);
        var report = reports.Single(r => r.ObservationConfigurationKind == ObservationConfigurationKind.WatchExpression && r.Revision == current.Revision);
        Assert.Equal(orderFlow, report.EntryResults.Select(result => (result.StatementId, result.Expression!)));
        Assert.All(report.EntryResults, result => Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, result.Status));

        await host.SetCurrentObservationSetAsync("ai-probe", ct);

        await TestWait.UntilAsync(
            () => configurations.LastOrDefault() is { } latest && latest.ProjectSnapshots.SelectMany(snapshot => snapshot.WatchExpressions).Select(entry => (entry.StatementId, entry.Expression)).SequenceEqual([(1, "payload.Count")]),
            "Watch Expression configuration switched to the new current set",
            ct);
    }

    [Fact]
    public async Task WaitPointObservationConfiguration_ShouldDeliverWireEntries_AndReportBinding()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.ObservationConfigurationBindingReport });
        var reports = new ConcurrentQueue<ObservationConfigurationBindingReport>();
        host.ObservationConfigurationBindingReported += reports.Enqueue;
        await host.StartAsync(ct);

        await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        var configurations = new ConcurrentQueue<ObservationConfigurationMessage>();
        session.RegisterAsyncHandler<ObservationConfigurationMessage>((message, _) =>
        {
            configurations.Enqueue(message);
            return Task.CompletedTask;
        });
        await ConnectAndRegisterAsync(session, host, ct);

        await host.PutObservationSetAsync(
            Default(
                WaitRow(ProjectStableKey, 0, TimeSpan.FromMilliseconds(250)).On(MinimalMap),
                WaitRow(ProjectStableKey, 1, Timeout.InfiniteTimeSpan).On(MinimalMap),
                WaitRow(ProjectStableKey, 9, TimeSpan.FromMilliseconds(100)).On(MinimalMap)),
            ct);

        await TestWait.UntilAsync(
            () => configurations.Count,
            count => count == 1,
            "WaitPoint configuration delivered",
            ct);
        var snapshot = Assert.Single(configurations.Single().ProjectSnapshots);
        Assert.Equal(BuildId, snapshot.BuildIdGuid);
        Assert.Collection(
            snapshot.WaitPoints,
            entry =>
            {
                Assert.Equal(0, entry.StatementId);
                Assert.Equal(250, entry.WaitMs);
                Assert.False(entry.Infinite);
            },
            entry =>
            {
                Assert.Equal(1, entry.StatementId);
                Assert.True(entry.Infinite);
            });

        await TestWait.UntilAsync(
            () => reports.Any(r => r.ObservationConfigurationKind == ObservationConfigurationKind.WaitPoint),
            "WaitPoint ObservationConfigurationBindingReport raised",
            ct);
        var report = reports.Single(r => r.ObservationConfigurationKind == ObservationConfigurationKind.WaitPoint);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, Assert.Single(report.EntryResults, r => r.StatementId == 0).Status);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, Assert.Single(report.EntryResults, r => r.StatementId == 1).Status);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, Assert.Single(report.EntryResults, r => r.StatementId == 9).Status);
        // A row that is off does not record values, so it does not appear in the Tracepoint report.
        Assert.DoesNotContain(reports, r => r.ObservationConfigurationKind == ObservationConfigurationKind.Tracepoint && r.EntryResults.Count > 0);
    }

    private static async Task ConnectAndRegisterAsync(
        WebSocketMessageBroker debuggeeSession,
        DebuggerHost host,
        CancellationToken ct)
    {
        await debuggeeSession.StartAsync(TestPorts.WebSocketUrl(TestPorts.ObservationConfigurationBindingReport), ct);
        await debuggeeSession.EnqueueAsync(
            new ProcessRegistrationMessage
            {
                ProcessId = ProcessId,
                ProcessName = "ObservationConfigurationReportTestProcess",
                RunStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                CommandLineArgs = string.Empty,
                MachineName = "TestMachine",
                RunIdGuid = Guid.NewGuid()
            },
            ct);
        await debuggeeSession.EnqueueAsync(ProjectRegistrationMessages.From(MinimalMap), ct);
        await TestWait.UntilAsync(
            () => ProcessOf(host, ProcessId)?.Projects.Count ?? 0,
            count => count > 0,
            "process and project registration observed on the debugger",
            ct);
    }

    private static ProjectInstrumentationMap MinimalMap => new()
    {
        BuildId = BuildId,
        ProjectName = "ReportProject",
        ProjectStableKey = ProjectStableKey,
        ProjectAbsolutePath = Path.GetTempPath(),
        FileMappings =
        [
            InstrumentationMapFactory.File("Report.cs", [InstrumentationMapFactory.Method("Report.Run()", 0)])
        ],
        StatementMappings =
        [
            InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 1, endLine: 1),
            InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 2, endLine: 2)
        ],
        StaticTypes = [],
        LoopMappings = [],
        LoopUnanalyzedEntryStatementIds = []
    };
}
