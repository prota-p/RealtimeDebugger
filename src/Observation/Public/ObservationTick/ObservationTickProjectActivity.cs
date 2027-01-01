using System.Threading;
using RealtimeDebugger.Observation.Domain.Models.ExecutionActivity;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Public.ObservationTick;

/// <summary>Execution activity view per project, exposed in ObservationTickUpdate.</summary>
/// <remarks>
/// The snapshot of the execution activity state is passed without copying it directly, so use this object only during the synchronous execution of the ObservationTick callback.
/// Neither this object itself nor any enumerable sequence or enumerator obtained from it may be held outside the callback.
/// </remarks>
public sealed class ObservationTickProjectActivity
{
    private readonly ObservedProject _project;
    private readonly ProjectInstrumentationMap _instrumentationMap;
    private readonly ulong _tickSeq;
    private readonly DateTimeOffset _timestamp;
    private readonly IReadOnlyList<LatestTraceValueChange> _latestTraceValueChanges;
    private int _isActive;

    internal ObservationTickProjectActivity(
        ObservedProject project,
        ulong tickSeq,
        DateTimeOffset timestamp,
        IReadOnlyList<LatestTraceValueChange> latestTraceValueChanges)
    {
        _project = project;
        _instrumentationMap = project.InstrumentationMap ?? throw new InvalidOperationException("ObservationTickProjectActivity requires loaded project instrumentation map.");
        _tickSeq = tickSeq;
        _timestamp = timestamp;
        _latestTraceValueChanges = latestTraceValueChanges;
    }

    /// <summary>Statements whose Latest Recorded Value changed in this tick, and the values (difference of the current values). The reader only has to apply this to its own snapshot.</summary>
    /// <remarks>A list of immutable values whose reference may be held outside the callback (the values are references to the same records as the Flight Recorder). Statements are not duplicated, and the order is not guaranteed.</remarks>
    public IReadOnlyList<LatestTraceValueChange> LatestTraceValueChanges
    {
        get
        {
            EnsureActive();
            return _latestTraceValueChanges;
        }
    }

    /// <summary>Statements held at a WaitPoint now (current value. Both finite and infinite).</summary>
    /// <remarks>
    /// An immutable dictionary, replaced only when it changes. Its reference may be held outside the callback, and a tick without a change returns the same reference
    /// (the reader only copies the reference; neither allocation nor folding is needed).
    /// </remarks>
    public IReadOnlyDictionary<int, HeldStatement> Held
    {
        get
        {
            EnsureActive();
            return _project.Held;
        }
    }

    /// <summary>The current set (current value). If it switched in this tick, the set switched to. null means not informed yet.</summary>
    /// <remarks>An immutable value that may be held outside the callback. The reader tells whether it switched by comparing the id with the value of the previous tick.</remarks>
    public ObservationSetRef? CurrentSet
    {
        get
        {
            EnsureActive();
            return _project.CurrentSet;
        }
    }

    /// <summary>Last wait per statement (the trace event of the end of a wait. Current value). Same contract as <see cref="Held"/> (an immutable dictionary. The same reference in a tick without a change).</summary>
    public IReadOnlyDictionary<int, WaitedStatement> Waited
    {
        get
        {
            EnsureActive();
            return _project.Waited;
        }
    }

    /// <summary>Identifier of the project. Match it with BuildId of <see cref="TraceEventEntry"/> / ObservationLossEntry.</summary>
    public Guid BuildId
    {
        get
        {
            EnsureActive();
            return _project.BuildId;
        }
    }

    public string ProjectName
    {
        get
        {
            EnsureActive();
            return _project.ProjectName;
        }
    }

    public ProjectInstrumentationMap InstrumentationMap
    {
        get
        {
            EnsureActive();
            return _instrumentationMap;
        }
    }

    public ulong TickSeq
    {
        get
        {
            EnsureActive();
            return _tickSeq;
        }
    }

    public DateTimeOffset Timestamp
    {
        get
        {
            EnsureActive();
            return _timestamp;
        }
    }

    internal void Activate()
    {
        Volatile.Write(ref _isActive, 1);
    }

    internal void Deactivate()
    {
        Volatile.Write(ref _isActive, 0);
    }

    public IEnumerable<(int FileIndex, ulong LastHitSeq)> EnumerateFiles()
    {
        using var enumerator = _project.EnumerateFileActivity().GetEnumerator();

        while (true)
        {
            EnsureActive();
            if (!enumerator.MoveNext())
            {
                yield break;
            }

            var (fileIndex, lastHitSeq) = enumerator.Current;
            EnsureActive();
            yield return (fileIndex, lastHitSeq);
        }
    }

    public IEnumerable<(int StatementId, ulong LastHitSeq)> EnumerateStatements(int fileIndex)
    {
        EnsureActive();
        using var enumerator = _project.EnumerateStatementActivity(fileIndex).GetEnumerator();

        while (true)
        {
            EnsureActive();
            if (!enumerator.MoveNext())
            {
                yield break;
            }

            var (statementId, lastHitSeq) = enumerator.Current;
            EnsureActive();
            yield return (statementId, lastHitSeq);
        }
    }

    /// <summary>Takes a point-in-time copy of the Execution Activity state (copy-within-the-window method). Only the array copy is done within the window, and serialization can be done outside it.</summary>
    internal ExecutionActivitySnapshot CaptureActivitySnapshot(int? processId)
    {
        EnsureActive();
        return _project.CaptureActivitySnapshot(processId, _tickSeq, _timestamp);
    }

    private void EnsureActive()
    {
        if (Volatile.Read(ref _isActive) == 0)
        {
            throw new InvalidOperationException(
                "ObservationTickProjectActivity is only valid while DebuggerHost.ObservationTickReceived is being raised.");
        }
    }
}
