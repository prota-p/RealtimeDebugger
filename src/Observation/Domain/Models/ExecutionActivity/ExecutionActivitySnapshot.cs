using RealtimeDebugger.Governance;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Domain.Models.ExecutionActivity;

/// <summary>Point-in-time copy of the Execution Activity state (copy-within-the-window approach). Taken inside the window of the tick callback, so that serialization outside the window stays tick-exact.</summary>
/// <remarks>Immutable once taken, and unaffected by updates of the live state. Taking it only copies dense arrays (on the order of tens of µs), and does not squeeze the processing time inside the window.</remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed class ExecutionActivitySnapshot
{
    public ProjectInstrumentationMap InstrumentationMap { get; }

    public int? ProcessId { get; }

    public ulong TickSeq { get; }

    public DateTimeOffset Timestamp { get; }

    private readonly ProjectActivityRecord _activity;

    internal ExecutionActivitySnapshot(
        ProjectInstrumentationMap instrumentationMap,
        int? processId,
        ulong tickSeq,
        DateTimeOffset timestamp,
        ProjectActivityRecord activity)
    {
        InstrumentationMap = instrumentationMap;
        ProcessId = processId;
        TickSeq = tickSeq;
        Timestamp = timestamp;
        _activity = activity;
    }

    public IEnumerable<(int FileId, ulong LastHitSeq)> EnumerateFiles() => _activity.EnumerateFiles();

    public IEnumerable<(int StatementId, ulong LastHitSeq)> EnumerateStatements(int fileId) => _activity.EnumerateStatements(fileId);

    public IEnumerable<(int MethodId, ulong LastHitSeq)> EnumerateMethods(int fileId) => _activity.EnumerateMethods(fileId);
}
