using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Tests.Unit.Observation.Support;

/// <summary>The inputs of the <c>TraceLogSessionWriter</c> tests (default run, Map of the project, hits), and building a writer with a fake IO.</summary>
internal static class TraceLogSessionWriterInputs
{
    public static readonly Guid BuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-000000000003");

    public const string ProjectStableKey = "tests/debuggees/TestProject";

    public static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-08-16T12:00:00+00:00");

    // The run id is an assumed value of what the debuggee assigns at startup. One default run (= the default process launch) is prepared.
    public static readonly Guid RunId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
    public static readonly DateTimeOffset RunStartedAt = BaseTime.AddSeconds(-30);

    public static (TraceLogSessionWriter Writer, RecordingSessionFileWriter FileWriter, DebuggerHostOptions Options) CreateWriter()
    {
        var options = new DebuggerHostOptions { RtdRootPath = "fake-root" };
        var fileWriter = new RecordingSessionFileWriter(SessionFileOperation.Append | SessionFileOperation.Delete);
        var writer = new TraceLogSessionWriter(NullLogger<TraceLogSessionWriter>.Instance, options, fileWriter);
        return (writer, fileWriter, options);
    }

    public static TraceHitEntry Hit(int statementId, int threadId, params (string Name, string Summary)[] variables)
        => new(
            BuildId,
            statementId,
            threadId,
            HitBaseTime,
            [.. variables.Select(variable => new VariableNode(variable.Name, "Int32", variable.Summary, VariableKind.Primitive, []))]);

    /// <summary>The wall-clock time per hit (a fixed value, used to verify at in the line output).</summary>
    public static readonly DateTimeOffset HitBaseTime = DateTimeOffset.Parse("2026-08-16T14:50:34.123456+09:00");

    /// <summary>File0 "App\Order.cs": Order.Place(line10 stmt0, line12 stmt1) / Order.Cancel(line20 stmt2).</summary>
    public static ProjectInstrumentationMap BuildMap()
        => new ProjectInstrumentationMapBuilder()
            .WithBuildId(BuildId)
            .WithProjectStableKey(ProjectStableKey)
            .AddFile("App\\Order.cs", ("Order.Place", 0), ("Order.Cancel", 2))
            .AddStatement(fileId: 0, methodId: 0, startLine: 10)
            .AddStatement(fileId: 0, methodId: 0, startLine: 12)
            .AddStatement(fileId: 0, methodId: 1, startLine: 20)
            .Build();

    public static ObservedProject CreateProject(ProjectInstrumentationMap map)
        => new(map.BuildId, "TestProject", projectRootPath: "", map,
            ObservedProcessBuilder.DefaultFlightRecorderRetention);

    /// <summary>Delivers one tick with the default run (RunId / RunStartedAt). Only the tests that try run boundaries specify the run.</summary>
    /// <param name="executionNodes">The nodes in the table of the run at this tick (the writer looks them up by tracing the parents from the node number of a hit).</param>
    public static void DeliverTick(
        TraceLogSessionWriter writer,
        ObservedProject project,
        ulong tickSeq,
        DateTimeOffset timestamp,
        IReadOnlyList<TraceEventEntry> events,
        IReadOnlyList<ObservationLossEntry>? sourceLosses = null,
        Guid? runId = null,
        DateTimeOffset? runStartedAt = null,
        int processId = 100,
        IReadOnlyList<ExecutionNodeEntry>? executionNodes = null,
        IReadOnlyDictionary<int, HeldStatement>? held = null,
        ObservationSetRef? currentSet = null)
        => ObservationTickDelivery.Deliver(
            writer.OnObservationTick, project, tickSeq, timestamp,
            runId ?? RunId, runStartedAt ?? RunStartedAt, events, sourceLosses, processId,
            executionNodes == null ? null : ExecutionNodeTable.Restore(executionNodes), held, currentSet);
}
