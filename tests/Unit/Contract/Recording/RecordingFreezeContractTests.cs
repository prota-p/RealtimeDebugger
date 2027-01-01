using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Unit.Support;

namespace RealtimeDebugger.Tests.Unit.Contract.Recording;

/// <summary>
/// Pins the shape of a Recording (the set of files Freeze writes). A debugger of another version or an AI reads the Recording later, so every written file is kept in one expected file.
/// </summary>
/// <remarks>
/// One run and one project hold a hit with nested values, the start and end of a finite wait, the start of an infinite wait with the held list, and losses.
/// The files are concatenated in order of their path relative to the Recording folder, under headings of the form <c>=== path</c>. For the copy of the Build Snapshot, only the paths are listed; the contents are not compared.
/// </remarks>
public sealed class RecordingFreezeContractTests
{
    private const string RtdRoot = "C:/rtd-contract-root";
    private const string ProjectStableKey = "src/Shop.Core";

    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-09-28T12:00:00+00:00");
    private static readonly Guid RunId = Guid.Parse("aaaaaaaa-1111-4222-8333-444444444444");
    private static readonly Guid BuildId = Guid.Parse("b1b1b1b1-0000-4000-8000-00000000000a");

    [Fact]
    public async Task Freeze_ShouldWriteExpectedRecording()
    {
        var ct = TestContext.Current.CancellationToken;
        var options = new DebuggerHostOptions { RtdRootPath = RtdRoot, FlightRecorderRingTicks = 8 };
        var map = BuildMap();
        var repository = new ProcessRepository();
        var process = new ObservedProcessBuilder()
            .WithProcessId(100)
            .WithProcessName("Shop.App")
            .WithRunId(RunId)
            .WithStartTime(BaseTime.AddSeconds(-30))
            .WithProject(map, ObservedProcessBuilder.DefaultFlightRecorderRetention)
            .RegisterTo(repository);
        var project = repository.GetProjects(RunId).Single();

        var snapshotFiles = new FakeBuildSnapshotFileStore();
        var buildSnapshotStore = BuildSnapshotStoreFactory.Create(options, snapshotFiles);
        await buildSnapshotStore.ImportAsync(map, DeliveredSourceSnapshots.Of(new Dictionary<string, string> { ["Checkout\\Order.cs"] = "class Order { }" }), ct);

        // The run's node table: the call of Order.Place is node 5 (no parent), and Order.Cancel called from inside it is node 6. Only waits point to node 7.
        // No trace event points to node 8, so it does not go into the Recording
        process.ExecutionNodes.Record(
            [
                new ExecutionNodeEntry(BuildId, NodeId: 5, ParentNodeId: 0, EntryStatementId: 0, ThreadId: 7),
                new ExecutionNodeEntry(BuildId, NodeId: 6, ParentNodeId: 5, EntryStatementId: 2, ThreadId: 7),
                new ExecutionNodeEntry(BuildId, NodeId: 7, ParentNodeId: 0, EntryStatementId: 2, ThreadId: 8),
                new ExecutionNodeEntry(BuildId, NodeId: 8, ParentNodeId: 0, EntryStatementId: 0, ThreadId: 9),
            ],
            tickSeq: 11,
            capacity: 100);

        RecordTick(
            project,
            tickSeq: 11,
            executed: [0],
            events: [Hit(statementId: 0, milliseconds: 1_150) with { ExecutionNodeId = 5, Seq = 1 }]);
        RecordTick(
            project,
            tickSeq: 12,
            executed: [1, 2],
            events:
            [
                Hit(statementId: 1, milliseconds: 1_230) with { ExecutionNodeId = 6, Seq = 2 },
                new WaitStartEntry(BuildId, StatementId: 1, ThreadId: 7, BaseTime.AddMilliseconds(1_230), LimitMs: 250, ExecutionNodeId: 6, Seq: 3),
                new WaitEndEntry(BuildId, StatementId: 1, ThreadId: 7, BaseTime.AddMilliseconds(1_480), WaitEndReason.Elapsed, WaitedMs: 250, LimitMs: 250, ExecutionNodeId: 6, Seq: 4),
                new WaitStartEntry(BuildId, StatementId: 2, ThreadId: 8, BaseTime.AddMilliseconds(1_481), LimitMs: null, ExecutionNodeId: 7, Seq: 5),
            ],
            sourceLosses:
            [
                ObservationLossEntry.FromSource(BuildId, ObservationLossKind.TraceEvent, fromTickSeq: 11, toTickSeq: 12, count: 4, firstSeq: 6),
                ObservationLossEntry.FromSource(BuildId, ObservationLossKind.Internal, fromTickSeq: 12, toTickSeq: 12, count: 1),
            ],
            held: new Dictionary<int, HeldStatement>
            {
                [2] = new(2, [new HeldThread(8, 7, BaseTime.AddMilliseconds(1_481), LimitMs: null, StartSeq: 5)], BaseTime.AddMilliseconds(1_481)),
            });

        var store = new FakeRecordingStore();
        var service = new FlightRecorderFreezeService(
            NullLogger<FlightRecorderFreezeService>.Instance,
            options,
            ObservationServiceFactory.CreateProcessRegistrationService(repository, buildSnapshotStore, options),
            store,
            buildSnapshotStore,
            ObservationServiceFactory.CreateScreenshotCaptureWorker(),
            ObservationServiceFactory.CreateScreenshotFreezeCopier(),
            // The freeze time is written in local time (the folder name and frozenAt). Fixed to UTC so that it does not depend on the machine's time zone.
            new ManualTimeProvider(BaseTime.AddMinutes(10), TimeZoneInfo.Utc));

        var result = await service.FreezeAsync(note: "決済の直前でカクついた", ct);

        Assert.NotNull(result);
        ExpectedFile.AssertMatches(
            ExpectedFile.PathOf("Contract", "Recording", "Expected", "recording.txt"),
            Render(result.RecordingDirectory, store, snapshotFiles));
    }

    /// <summary>file0(Checkout/Order.cs): Order.Place(stmt 0 line 10, stmt 1 line 12) / Order.Cancel(stmt 2 line 20).</summary>
    private static ProjectInstrumentationMap BuildMap() =>
        InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectStableKey: ProjectStableKey,
            projectName: "Shop.Core",
            files:
            [
                InstrumentationMapFactory.File(
                    "Checkout\\Order.cs",
                    [InstrumentationMapFactory.Method("Order.Place"), InstrumentationMapFactory.Method("Order.Cancel")]),
            ],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 10, startColumn: 9, endColumn: 31),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 12, startColumn: 9, endColumn: 40),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 20, startColumn: 9, endColumn: 22),
            ],
            projectAbsolutePath: @"C:\repo\src\Shop.Core");

    /// <summary>A hit with nested values (a string, a null and an unevaluable value under an object) and a Watch Expression result.</summary>
    private static TraceHitEntry Hit(int statementId, int milliseconds)
        => new(
            BuildId,
            statementId,
            ThreadId: 7,
            BaseTime.AddMilliseconds(milliseconds),
            [
                new VariableNode(
                    "order",
                    "Shop.Order",
                    "Order #42",
                    VariableKind.Object,
                    [
                        new VariableNode("Sku", "System.String", "A-1", VariableKind.String, []),
                        new VariableNode("Coupon", string.Empty, "null", VariableKind.Null, []),
                        new VariableNode("_lines", "System.Int32", "3", VariableKind.Primitive, [], IsNonPublic: true),
                        new VariableNode("Lines[9]", string.Empty, "<index out of range>", VariableKind.Unspecified, [], EvaluationStatus.IndexOutOfRange),
                    ]),
                new VariableNode("retries", "System.Int32", "2", VariableKind.Primitive, []),
            ])
        {
            WatchExpressions = [new VariableNode("order.Total", "System.Decimal", "9.5", VariableKind.Primitive, [])],
        };

    /// <summary>Records one tick in the same order as tick processing (Layer 1 → Layer 2) and with the same tick wall-clock time.</summary>
    private static void RecordTick(
        ObservedProject project,
        ulong tickSeq,
        int[] executed,
        IReadOnlyList<TraceEventEntry> events,
        IReadOnlyList<ObservationLossEntry>? sourceLosses = null,
        IReadOnlyDictionary<int, HeldStatement>? held = null)
    {
        var tickAt = BaseTime.AddMilliseconds(tickSeq * 100.0);
        project.RecordActivityDiff([executed.Aggregate(0, (bits, statementId) => bits | (1 << statementId))], tickSeq, tickAt);
        project.RecordTraceTick(tickSeq, tickAt, events, sourceLosses ?? [], held);
    }

    private static string Render(string recordingDirectory, FakeRecordingStore store, FakeBuildSnapshotFileStore snapshotFiles)
    {
        var written = store.Written.ToDictionary(pair => RelativePath(recordingDirectory, pair.Key), pair => (string?)pair.Value);
        var prefix = Path.GetFullPath(recordingDirectory) + Path.DirectorySeparatorChar;
        foreach (var path in snapshotFiles.Files.Keys.Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            written.Add(RelativePath(recordingDirectory, path), null);
        }

        var builder = new StringBuilder();
        foreach (var (path, content) in written.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (content == null)
            {
                builder.Append("=== ").Append(path).Append(" （ビルドスナップショットの写し。中身は比べない）\n");
                continue;
            }

            builder.Append("=== ").Append(path).Append('\n').Append(content);
            if (!content.EndsWith('\n'))
            {
                builder.Append('\n');
            }
        }

        return builder.ToString();
    }

    private static string RelativePath(string recordingDirectory, string path)
        => Path.GetRelativePath(recordingDirectory, path).Replace('\\', '/');
}
