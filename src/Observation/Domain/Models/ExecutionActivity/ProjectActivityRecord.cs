using RealtimeDebugger.Governance;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Domain.Models.ExecutionActivity;

/// <summary>Execution Activity per project (last hit TickSeq for each statement / method / file). Kept inside ObservedProject and not exposed outside the boundary.</summary>
/// <remarks>
/// Held in dense arrays, because statementId / fileId / methodId within a file are sequential numbers of the Instrumentation Map (= array indexes).
/// A slot value is the last hit TickSeq (1-based), and 0 is the sentinel = not executed. Enumeration does not return slots that are not executed.
/// </remarks>
[DomainRole(DomainRole.AggregatePart)]
internal sealed class ProjectActivityRecord
{
    private readonly ulong[] _statements;
    private readonly ulong[][] _methods;
    private readonly ulong[] _files;

    // fileId → the list of statementIds that belong to that file (an immutable index built from the Map; shared between copies).
    private readonly int[][] _statementIdsByFile;

    public ProjectActivityRecord(ProjectInstrumentationMap instrumentationMap)
    {
        var fileCount = instrumentationMap.FileMappings.Count;
        _statements = new ulong[instrumentationMap.StatementMappings.Count];
        _files = new ulong[fileCount];
        _methods = new ulong[fileCount][];
        for (var fileId = 0; fileId < fileCount; fileId++)
        {
            _methods[fileId] = new ulong[instrumentationMap.FileMappings[fileId].MethodMappings.Count];
        }

        _statementIdsByFile = BuildStatementIdsByFile(instrumentationMap, fileCount);
    }

    private ProjectActivityRecord(ProjectActivityRecord source)
    {
        _statements = [.. source._statements];
        _files = [.. source._files];
        _methods = new ulong[source._methods.Length][];
        for (var fileId = 0; fileId < _methods.Length; fileId++)
        {
            _methods[fileId] = [.. source._methods[fileId]];
        }

        _statementIdsByFile = source._statementIdsByFile;
    }

    private static int[][] BuildStatementIdsByFile(ProjectInstrumentationMap instrumentationMap, int fileCount)
    {
        var statementMappings = instrumentationMap.StatementMappings;
        var counts = new int[fileCount];
        foreach (var statement in statementMappings)
        {
            if ((uint)statement.FileId < (uint)fileCount)
            {
                counts[statement.FileId]++;
            }
        }

        var statementIdsByFile = new int[fileCount][];
        for (var fileId = 0; fileId < fileCount; fileId++)
        {
            statementIdsByFile[fileId] = new int[counts[fileId]];
            counts[fileId] = 0;
        }

        for (var statementId = 0; statementId < statementMappings.Count; statementId++)
        {
            var fileId = statementMappings[statementId].FileId;
            if ((uint)fileId < (uint)fileCount)
            {
                statementIdsByFile[fileId][counts[fileId]++] = statementId;
            }
        }

        return statementIdsByFile;
    }

    /// <summary>Makes a point-in-time copy of the current state (must be called inside the window of the tick consumer callback). The index is shared because it is immutable.</summary>
    public ProjectActivityRecord Clone() => new(this);

    public void RecordHit(int fileId, int statementId, int methodId, ulong tickSeq)
    {
        // Ids inconsistent with the Map (outside the array range) are not recorded.
        if ((uint)statementId < (uint)_statements.Length)
        {
            _statements[statementId] = tickSeq;
        }

        if ((uint)fileId < (uint)_files.Length)
        {
            _files[fileId] = tickSeq;

            var methods = _methods[fileId];
            if ((uint)methodId < (uint)methods.Length)
            {
                methods[methodId] = tickSeq;
            }
        }
    }

    public IEnumerable<(int FileId, ulong LastHitSeq)> EnumerateFiles()
    {
        for (var fileId = 0; fileId < _files.Length; fileId++)
        {
            var lastHitSeq = _files[fileId];
            if (lastHitSeq != 0)
            {
                yield return (fileId, lastHitSeq);
            }
        }
    }

    public IEnumerable<(int StatementId, ulong LastHitSeq)> EnumerateStatements(int fileId)
    {
        if ((uint)fileId >= (uint)_statementIdsByFile.Length)
        {
            yield break;
        }

        foreach (var statementId in _statementIdsByFile[fileId])
        {
            var lastHitSeq = _statements[statementId];
            if (lastHitSeq != 0)
            {
                yield return (statementId, lastHitSeq);
            }
        }
    }

    public IEnumerable<(int MethodId, ulong LastHitSeq)> EnumerateMethods(int fileId)
    {
        if ((uint)fileId >= (uint)_methods.Length)
        {
            yield break;
        }

        var methods = _methods[fileId];
        for (var methodId = 0; methodId < methods.Length; methodId++)
        {
            var lastHitSeq = methods[methodId];
            if (lastHitSeq != 0)
            {
                yield return (methodId, lastHitSeq);
            }
        }
    }
}
