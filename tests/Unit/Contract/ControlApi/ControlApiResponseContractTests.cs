using RealtimeDebugger.Observation.Domain.Models.Processes;
using System.Text.Json;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Application.Conversion;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Domain.Models.Usage;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ControlApi;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;

namespace RealtimeDebugger.Tests.Unit.Contract.ControlApi;

/// <summary>
/// Pins the shape of the Control API response bodies. AI and scripts read them by field name, so DTOs built from representative values are serialized with the product's JSON options (<see cref="ControlApiJson"/>) and compared with the expected files.
/// </summary>
public sealed class ControlApiResponseContractTests
{
    private static readonly Guid RunId = Guid.Parse("aaaaaaaa-1111-4222-8333-444444444444");
    private static readonly Guid BuildId = Guid.Parse("b1b1b1b1-0000-4000-8000-00000000000a");
    private const string Key = "src/Shop.Core";
    private static readonly DateTimeOffset At = DateTimeOffset.Parse("2026-09-28T12:00:01.2345678+09:00");

    public static TheoryData<string> Cases =>
    [
        "runs", "records", "snapshot", "inspect-success", "inspect-failure", "freeze-success", "freeze-output-unavailable",
        "statements", "statement", "config", "config-accepted", "config-rejected", "notices", "windows", "recordings", "error",
    ];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Response_ShouldMatchExpectedJson(string name)
    {
        var json = JsonSerializer.Serialize(ResponseOf(name), IndentedOptions);

        ExpectedFile.AssertMatches(
            ExpectedFile.PathOf("Contract", "ControlApi", "Expected", $"{name}.response.json"),
            json + "\n");
    }

    // Copies the product's options and adds only indentation (the encoder is the same, so field names, order and value text do not differ from the wire).
    private static readonly JsonSerializerOptions IndentedOptions = new(ControlApiJson.Options) { WriteIndented = true };

    // A run with a value in every usage field (the usage of the other run has not arrived yet).
    private static ObservationUsageSummary Usage() => new(
        WindowSeconds: 3,
        TraceEvents: new UsageAmount(492, 4096),
        TickBytes: new UsageAmount(14_050_000, 16_711_680),
        Cycle: new CycleUsage(8_000, 100_000),
        BusiestThread: new ThreadCaptureUsage(7, 1_230_000, 3_000_000),
        SeekBack:
        [
            new SeekBackUsage(Key, BuildId, 200.5, 300, SeekBackShortenedBy.Memory, new UsageAmount(67_000_000, 67_108_864),
                new SessionFileSeekBack(95.5, 600, SeekBackShortenedBy.FileSize)),
            new SeekBackUsage(null, Guid.Parse("b2b2b2b2-0000-4000-8000-00000000000b"), 12, 300, SeekBackShortenedBy.NotYetFull, new UsageAmount(1_200_000, 67_108_864)),
        ],
        HeaviestStatements:
        [
            new StatementUsage(Key, BuildId, 42, 120, 3_100, 400, 71_000, 4_000, [new WatchExpressionUsage("History", 59_320)]),
        ]);

    private static object ResponseOf(string name) => name switch
    {
        "runs" => new RunListResponse(
        [
            new RunSummary(RunId, 100, "Shop.App", At.AddMinutes(-5), "BUILD-HOST-01", "夜間の再現", "Shop.App", [new ProjectSummary("Shop.Core", Key, BuildId, BuildSnapshotState.Complete, [new SourceFileDrift("Orders/Checkout.cs", SourceDriftKind.Modified), new SourceFileDrift("Orders/Legacy.cs", SourceDriftKind.Unverifiable)]), new ProjectSummary("Vendor.Lib", null, Guid.Parse("b2b2b2b2-0000-4000-8000-00000000000b"), new BuildSnapshotState(BuildSnapshotSource.Partial, null, ["Generated/Table.cs"]), null)], [], Usage()),
            new RunSummary(Guid.Parse("bbbbbbbb-1111-4222-8333-444444444444"), 200, "Shop.Worker", At, "BUILD-HOST-01", null, null, [],
                [new UnrecordedObservationSummary(UnrecordedObservationReason.ProjectNotRegistered, Guid.Parse("cccccccc-1111-4222-8333-444444444444"), null, 42)]),
        ]),
        "records" => new LiveRecordsResponse(
            RunId,
            BuildId,
            Key,
            new LiveActivityRecordsResponse(10, 13, 11, 12, IsHeadTruncated: true, IsTailPending: true, [Activity(11, 0b01), Activity(12, 0b110)]),
            new LiveTraceRecordsResponse(10, 13, 11, 12, IsHeadTruncated: true, IsTailPending: true, [Trace(12)], Nodes())),
        "snapshot" => new LiveSnapshotResponse(
            RunId,
            BuildId,
            Key,
            RequestedTickSeq: 12,
            RetainedFromTickSeq: 11,
            LatestObservedTickSeq: 12,
            IsBeforeRetainedWindow: false,
            IsTailPending: false,
            new ObservationSnapshotResponse(
                TickSeq: 12,
                TraceUnknownRange: new TickSeqRange(12, 12),
                [
                    new StatementObservationResponse(0, LastHitTickSeq: 11, LatestTraceStatus.Recorded, new RecordedTraceValueResponse(11, Hit(0))),
                    new StatementObservationResponse(1, LastHitTickSeq: 12, LatestTraceStatus.Unknown, LatestTrace: null),
                    new StatementObservationResponse(2, LastHitTickSeq: 0, LatestTraceStatus.NotExecuted, LatestTrace: null),
                ],
                Held(),
                [new WaitedStatement(1, 12, 7, 250, At)],
                new ObservationSetRef("checkout", "Checkout"),
                Activity(12, 0b110),
                Trace(12),
                Nodes())),
        "inspect-success" => new InspectResponse(
            "req-0001",
            RunId,
            BuildId,
            Key,
            0,
            "order",
            InspectResponseStatus.Success,
            new TraceValueExpressionCompilationResult(0, "order", TraceValueExpressionCompilationStatus.Accepted, string.Empty),
            string.Empty,
            AllFieldsValue(),
            new TraceValueExtent(Depth: 1, Elements: 100, Chars: 256),
            ElapsedMicros: 1_234),
        "inspect-failure" => InspectResolutionFailureFactory.ProjectNotFound(RunId, buildId: null, 3, "order.Total"),
        "freeze-success" => new FreezeCommandResponse(FreezeCommandStatus.Success, "2026-09-28_120001", "C:/work/.rtd/recordings/2026-09-28_120001", [new FreezeNotFrozenProject(RunId, BuildId, "Shop.Core", global::RealtimeDebugger.Observation.Public.Recording.RecordingNotFrozenReason.TooLarge)]),
        "freeze-output-unavailable" => new FreezeCommandResponse(FreezeCommandStatus.OutputUnavailable, null, null),
        "statements" => new StatementListResponse(RunId, BuildId, Key, [Location(0, "http://localhost:5050/?run=aaaaaaaa&statement=0"), Location(1, focusLink: null)]),
        "statement" => new StatementLatestResponse(
            RunId,
            BuildId,
            Key,
            Location(0, focusLink: null),
            LatestObservedTickSeq: 12,
            new StatementObservationResponse(0, LastHitTickSeq: 11, LatestTraceStatus.Recorded, new RecordedTraceValueResponse(11, Hit(0)))),
        "config" => new ObservationConfigurationResponse(
            7,
            ObservationSet.DefaultId,
            new Dictionary<string, ObservationSetDocument>(StringComparer.Ordinal)
            {
                [ObservationSet.DefaultId] = ObservationConfigurationDocumentMapper.ToDocument(new ObservationSet(
                    ObservationSet.DefaultId,
                    ObservationSet.DefaultId,
                    [
                        new ObservationSetRow(Key, 0, TraceIntent.Of("order.Lines[0].Sku"), Wait: null, Anchor("var order = Load(id);"), "合計の確定"),
                        new ObservationSetRow(Key, 2, Trace: null, Timeout.InfiniteTimeSpan, Anchor("Pay(order);")),
                        new ObservationSetRow(Key, 1, new TraceIntent(Enabled: false, []), TimeSpan.FromMilliseconds(250), Anchor("Render(order);")),
                    ])),
                ["ai-probe"] = ObservationConfigurationDocumentMapper.ToDocument(new ObservationSet(
                    "ai-probe",
                    "AI の調べ",
                    [new ObservationSetRow(Key, 0, new TraceIntent(Enabled: true, [new WatchExpression("order.Total"), new WatchExpression("order.Lines", Depth: 1, Elements: 10, Chars: 4000, Steps: 20000)]), Wait: null, Anchor("var order = Load(id);"))],
                    "決済の遅れを調べる")),
            },
            ObservationConfigurationDocumentMapper.ToDocuments(new Dictionary<string, ScreenshotEntry>
            {
                [Key] = WindowScreenshot(Key, "Shop - Edge", "msedge"),
            })!,
            [BindingReport(7)],
            [new ObservationConfigurationAppliedReport(RunId, BuildId, Key, 7, 1024,
            [
                new TraceValueExpressionCompilationResult(0, "order.Lines[0].Sku", TraceValueExpressionCompilationStatus.Accepted, string.Empty),
                new TraceValueExpressionCompilationResult(0, "order.(", TraceValueExpressionCompilationStatus.ParseError, "Unexpected token '('."),
            ])],
            new ObservationConfigurationPersistenceState(
                "C:/work/.rtd/config/observation/sets",
                new ObservationConfigurationPersistenceFailure(ObservationConfigurationPersistenceFailureKind.Save, "The disk is full.", At))),
        "config-accepted" => ObservationConfigurationAcceptance.Accepted(8, [BindingReport(8)]),
        "config-rejected" => ObservationConfigurationAcceptance.Rejected(
            [
                new ObservationConfigurationValidationError(ObservationConfigurationValidationErrorKind.InvalidWait, $"sets['default'].rows['{Key}', 1]", "1500"),
                new ObservationConfigurationValidationError(ObservationConfigurationValidationErrorKind.EntryNotFound, "sets['gone']", null),
            ],
            currentRevision: 7),
        "notices" => new NoticeListResponse(
        [
            new Notice(1, At, NoticeKind.ObservationConfigurationRejected, RunId, BuildId, Key, 1, ObservationSet.DefaultId, null, 7, "InvalidWait at sets['default'].rows['src/Shop.Core', 1]"),
            new Notice(2, At, NoticeKind.RegistrationRejected, null, null, null, null, null, null, null, "Process registration RunId must not be empty."),
            new Notice(3, At, NoticeKind.ObservationNotRecorded, null, null, null, null, null, null, null, "Observation ticks from a connection without process registration are not recorded."),
        ]),
        "recordings" => new RecordingListResponse(
        [
            new OpenedRecordingReadReport(
                "20260928T120001Z",
                [
                    new OpenedRecordingRunReadReport(
                        RunId,
                        [
                            new OpenedRecordingProjectReadReport(BuildId, "Shop.Core", RecordingProjectReadStatus.Restored, RecordingMapState.Bundled, 3),
                            new OpenedRecordingProjectReadReport(Guid.Parse("b2b2b2b2-0000-4000-8000-00000000000b"), "Shop.Web", RecordingProjectReadStatus.FilesMissing, RecordingMapState.NotBundled, 0),
                        ],
                        new OpenedRecordingExecutionNodesReadReport(RecordingExecutionNodesReadStatus.OtherRun, 0)),
                ]),
        ]),
        "windows" => new WindowListResponse([new TopLevelWindow("Shop - Edge", "msedge", 4242), new TopLevelWindow("Shop.App", "Shop.App", 100)], ScreenshotCaptureAvailability.Available),
        "error" => new ControlApiErrorResponse("query parameter 'tick' must be an unsigned integer"),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    /// <summary>A statement that belongs to a method (a variable whose static type is known, and a variable whose type contains a type parameter).</summary>
    private static StatementLocationResponse Location(int statementId, string? focusLink)
        => new(statementId, "Orders/Checkout.cs", "Shop.Core.Checkout.Submit(Order)", new StatementSpanResponse(40 + statementId, 9, 40 + statementId, 31),
            [new StatementLocalResponse("order", "Shop.Order"), new StatementLocalResponse("item", null)], focusLink);

    private static ActivityRecordResponse Activity(ulong tickSeq, int executedBits)
        => new(tickSeq, At.AddMilliseconds((double)tickSeq), [executedBits]);

    /// <summary>Puts in one tick the 3 kinds of trace event (a hit that points to a node, the start of an infinite and a finite wait, an end with a reason, a hit that did not capture Locals), the 2 kinds of loss, the held list, and the current set that changed.</summary>
    private static TraceRecordResponse Trace(ulong tickSeq)
        => new(
            tickSeq,
            At,
            [
                new TraceHitEntry(BuildId, 0, 7, At, Values(), ExecutionNodeId: 6, Seq: 21) { WatchExpressions = WatchExpressions() },
                new WaitStartEntry(BuildId, 2, 8, At, LimitMs: null, ExecutionNodeId: 3, Seq: 22),
                new WaitEndEntry(BuildId, 2, 9, At, WaitEndReason.Disconnect, WaitedMs: 40, LimitMs: 500, Seq: 23),
                new WaitStartEntry(BuildId, 2, 10, At, LimitMs: 250, Seq: 24),
                // A hit under a configuration that does not capture Locals (Locals is empty, and the hit has the mark)
                new TraceHitEntry(BuildId, 4, 7, At, [], Seq: 25) { WatchExpressions = WatchExpressions(), LocalsNotRecorded = true },
            ],
            [
                ObservationLossEntry.FromSource(BuildId, ObservationLossKind.TraceEvent, 11, 12, 4, firstSeq: 26),
                ObservationLossEntry.FromSource(BuildId, ObservationLossKind.Internal, 12, 12, 1),
            ],
            Held(),
            new ObservationSetRef("checkout", "Checkout"));

    /// <summary>2 threads are held at statement 2, one infinite (node 3) and one finite.</summary>
    private static IReadOnlyList<HeldStatement> Held() =>
        [new HeldStatement(2, [new HeldThread(8, 3, At, LimitMs: null, StartSeq: 22), new HeldThread(10, 0, At, LimitMs: 250, StartSeq: 24)], At)];

    /// <summary>The node that the hit in the response points to (6), and its parent (5). The parent may be a node of another project.</summary>
    private static IReadOnlyList<ExecutionNodeEntry> Nodes() =>
    [
        new(Guid.Parse("b2b2b2b2-0000-4000-8000-00000000000b"), NodeId: 5, ParentNodeId: 0, EntryStatementId: 2, ThreadId: 7),
        new(BuildId, NodeId: 6, ParentNodeId: 5, EntryStatementId: 0, ThreadId: 7),
    ];

    private static TraceHitEntry Hit(int statementId) => new(BuildId, statementId, 7, At, Values()) { WatchExpressions = WatchExpressions() };

    private static IReadOnlyList<VariableNode> WatchExpressions() => [new VariableNode("order.Total", "System.Decimal", "9.5", VariableKind.Primitive, [])];

    private static IReadOnlyList<VariableNode> Values() =>
    [
        new VariableNode(
            "order",
            "Shop.Order",
            "Order #42",
            VariableKind.Object,
            [
                new VariableNode("Sku", "System.String", "A-1", VariableKind.String, []),
                new VariableNode("_lines", "System.Int32", "3", VariableKind.Primitive, [], IsNonPublic: true),
                new VariableNode("Lines[9]", string.Empty, "<index out of range>", VariableKind.Unspecified, [], EvaluationStatus.IndexOutOfRange),
            ]),
    ];

    /// <summary>An example in which every field of a value node appears (fields with default values are omitted, so some fields do not appear in the other examples).</summary>
    private static VariableNode AllFieldsValue() => new(
        "order",
        "Shop.Order",
        "Order #42",
        VariableKind.Object,
        [
            new VariableNode("[0]", "Shop.Line", "A-1 x 2", VariableKind.Object, [], NeedsCast: true),
            new VariableNode("_lines", "System.Int32", "3", VariableKind.Primitive, [], IsNonPublic: true),
        ],
        EvaluationStatus.Ok,
        ChildCastTypeName: "Shop.Order",
        Sequence: new SequenceState(SequenceStatus.Taken, 1234, More: true),
        OriginalLength: 4812,
        IsNodeLimited: true);

    private static ObservationConfigurationBindingReport BindingReport(long revision)
        => new(ObservationConfigurationKind.WaitPoint, revision, Key, BuildId,
        [
            new ObservationConfigurationEntryBindingResult(2, null, ObservationConfigurationEntryBindingStatus.Bound, null),
            new ObservationConfigurationEntryBindingResult(99, null, ObservationConfigurationEntryBindingStatus.Unbound, "StatementId 99 is outside the instrumentation map (StatementCount=3)"),
            new ObservationConfigurationEntryBindingResult(1, null, ObservationConfigurationEntryBindingStatus.Invalid, "duplicate row for StatementId 1 in set 'default'"),
        ]);

    private static StatementAnchor Anchor(string text) => new("Orders/Checkout.cs", "Shop.Core.Checkout.Submit(Order)", text, 0);
}
