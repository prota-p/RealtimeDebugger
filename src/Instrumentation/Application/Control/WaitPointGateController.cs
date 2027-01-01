using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace RealtimeDebugger.Instrumentation.Application.Control;

/// <summary>Application part that owns the release gates of WaitPoints (the actual waiting and release of waiters).</summary>
/// <remarks>
/// <see cref="WaitPointRegistry"/> holds only the values for the wait decision; the actual waiting and release of threads live here (inspect-and-waitpoint.md「WaitPoint の実行制御モデル」).
/// There is one gate per validity period of an entry, and **once opened, it never closes again** (re-enabling creates a new gate).
/// A race between reading the configuration and obtaining the gate falls, at worst, to passing immediately.
/// </remarks>
internal sealed class WaitPointGateController : System.IDisposable
{
    private sealed class Gate
    {
        public Gate(int waitMilliseconds)
        {
            WaitMilliseconds = waitMilliseconds;
            Event = new ManualResetEventSlim(initialState: false);
        }

        public int WaitMilliseconds { get; }

        // Not disposed: to avoid creating a race between waiting threads and Dispose (the number of gates is bounded by the number of WaitPoints).
        public ManualResetEventSlim Event { get; }

        // Release cause passed to the waiters. Written before Event.Set() (Set / Wait is the synchronization point, so it is visible to readers after Wait returns).
        public WaitEndCause ReleaseCause;
    }

    /// <summary>Set of gates for one project. Not modified after construction (replaced as a whole by copy-on-write).</summary>
    private sealed class ProjectGates
    {
        public ProjectGates(Dictionary<int, Gate> gatesByStatement)
        {
            GatesByStatement = gatesByStatement;
        }

        public Dictionary<int, Gate> GatesByStatement { get; }
    }

    // Protects: adding, replacing, and removing project → ProjectGates mappings (the single-writer apply and the release of everything on disconnect / stop come from different threads).
    private readonly ConcurrentDictionary<ProjectRuntimeState, ProjectGates> _projects = new ConcurrentDictionary<ProjectRuntimeState, ProjectGates>();

    private readonly TraceEventBuffer _eventBuffer;

    private readonly StoppedThreadRegistry _stoppedThreads;

    private readonly WaitPointInspectEndpointRegistry _inspectEndpointRegistry;

    // After shutdown: existing waiters have been released, and no further apply or wait is accepted.
    private volatile bool _releasedPermanently;

    public WaitPointGateController(
        TraceEventBuffer eventBuffer, StoppedThreadRegistry stoppedThreads, WaitPointInspectEndpointRegistry inspectEndpointRegistry)
    {
        _eventBuffer = eventBuffer ?? throw new ArgumentNullException(nameof(eventBuffer));
        _stoppedThreads = stoppedThreads ?? throw new ArgumentNullException(nameof(stoppedThreads));
        _inspectEndpointRegistry = inspectEndpointRegistry ?? throw new ArgumentNullException(nameof(inspectEndpointRegistry));
    }

    /// <summary>Applies a WaitPoint configuration snapshot to the set of gates by replacement, and opens every old gate that was not carried over.</summary>
    /// <remarks>Assumes serial processing on the receive loop (single-writer). Empty entries mean clearing everything.</remarks>
    public void ApplySnapshot(ProjectRuntimeState projectState, IReadOnlyList<WaitPointRuntimeEntry> entries)
    {
        if (_releasedPermanently)
        {
            return;
        }

        _projects.TryGetValue(projectState, out var oldGates);

        var nextGatesByStatement = new Dictionary<int, Gate>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry.WaitMilliseconds == 0)
            {
                continue;
            }

            // Entry identity: if StatementId + the Wait value are the same, carry over the gate (resending the same configuration does not release waiters)
            if (oldGates != null
                && oldGates.GatesByStatement.TryGetValue(entry.StatementId, out var existingGate)
                && existingGate.WaitMilliseconds == entry.WaitMilliseconds)
            {
                nextGatesByStatement[entry.StatementId] = existingGate;
            }
            else
            {
                nextGatesByStatement[entry.StatementId] = new Gate(entry.WaitMilliseconds);
            }
        }

        _projects[projectState] = new ProjectGates(nextGatesByStatement);

        // Replacement = clearing the old generation at once. Open every old gate that was not carried over to the new set (releases the waiters of changed and removed entries)
        if (oldGates != null)
        {
            foreach (var pair in oldGates.GatesByStatement)
            {
                if (!nextGatesByStatement.TryGetValue(pair.Key, out var keptGate) || !ReferenceEquals(keptGate, pair.Value))
                {
                    OpenGate(pair.Value, WaitEndCause.Resume);
                }
            }
        }

        // Closes the race where shutdown ran during apply: the new gates already published are opened too (an open gate is harmless)
        if (_releasedPermanently)
        {
            ReleaseGates(nextGatesByStatement, WaitEndCause.Shutdown);
        }
    }

    /// <summary>Executes the Wait of a statement on the current gate. Returns immediately if there is no gate (configuration cleared, or after disconnect).</summary>
    /// <remarks>
    /// The caller's decision is the value at the time of Emit, so the current set of gates is read again here.
    /// If the configuration was cleared after Emit, there is no gate and it does not wait (never starts a new wait on a disabled old generation).
    /// A finite Wait waits for the signal of the gate with a timeout, and an indefinite one waits for the same signal without a timeout (no short-interval polling).
    /// </remarks>
    public void Wait(ProjectRuntimeState projectState, int statementId)
    {
        if (_releasedPermanently)
        {
            return;
        }

        if (!_projects.TryGetValue(projectState, out var gates)
            || !gates.GatesByStatement.TryGetValue(statementId, out var gate)
            || gate.Event.IsSet)
        {
            return;
        }

        // Look it up only once, before waiting, so that the start, the end, and the list point to the same node.
        var node = projectState.ResolveHitNode(statementId, ExecutionNodeContext.Current);
        var buildId = projectState.BuildId;
        var threadId = Environment.CurrentManagedThreadId;
        var limit = gate.WaitMilliseconds;

        // Finite and indefinite take the same path: start row → add to the list → wait → remove from the list → end row. Rows can be dropped, but the list is what says "held"
        var startedAt = Stopwatch.GetTimestamp();
        var startSeq = _eventBuffer.Append(TraceEventRecord.WaitStart(buildId, statementId, threadId, startedAt, limit, node));
        _stoppedThreads.Add(new StoppedThread(buildId, statementId, threadId, startedAt, limit, startSeq, node));
        WaitEndCause cause;
        try
        {
            cause = WaitOnGate(gate, threadId, startedAt);
        }
        finally
        {
            _stoppedThreads.Remove(threadId, startSeq);
        }

        // The ms is measured, not the configured value (shorter if released early because the entry was removed)
        var endedAt = Stopwatch.GetTimestamp();
        var waitedMilliseconds = (int)Math.Min(int.MaxValue, (endedAt - startedAt) * 1000L / Stopwatch.Frequency);
        _eventBuffer.Append(TraceEventRecord.WaitEnd(buildId, statementId, threadId, endedAt, cause, waitedMilliseconds, limit, node));
    }

    /// <summary>
    /// Latest Inspect while waiting: the waiting thread does not pump the normal message queue; it runs only the Inspect evaluations that arrive at the Wait-only endpoint and returns to the Wait.
    /// A finite wait waits only for the remaining time and leaves when the time comes.
    /// </summary>
    private WaitEndCause WaitOnGate(Gate gate, int threadId, long startedAt)
    {
        var endpoint = new WaitPointInspectEndpoint();
        _inspectEndpointRegistry.Register(threadId, endpoint);
        try
        {
            var handles = new WaitHandle[] { gate.Event.WaitHandle, endpoint.WorkSignal };
            while (true)
            {
                var timeout = RemainingMilliseconds(gate.WaitMilliseconds, startedAt);
                var signaled = timeout != 0 && WaitHandle.WaitAny(handles, timeout) != WaitHandle.WaitTimeout;

                // Always drain before leaving, so that work arriving at the same time as the release signal is not missed
                endpoint.DrainAndExecute();
                if (gate.Event.IsSet)
                {
                    return gate.ReleaseCause;
                }

                if (!signaled)
                {
                    return WaitEndCause.Elapsed;
                }
            }
        }
        finally
        {
            // The teardown order closes the race: unregister → close (later posts fall back to normal dispatch) → final drain of the accepted work
            _inspectEndpointRegistry.Unregister(threadId, endpoint);
            endpoint.Close();
            endpoint.DrainAndExecute();
        }
    }

    /// <summary>Remaining wait time (ms). <see cref="Timeout.Infinite"/> if indefinite, 0 if the time has come.</summary>
    private static int RemainingMilliseconds(int limitMilliseconds, long startedAt)
    {
        if (limitMilliseconds == Timeout.Infinite)
        {
            return Timeout.Infinite;
        }

        var elapsed = (Stopwatch.GetTimestamp() - startedAt) * 1000L / Stopwatch.Frequency;
        return (int)Math.Max(0L, limitMilliseconds - elapsed);
    }

    /// <summary>Opens every gate of every project and empties the sets of gates (fail-open on Debugger disconnect). Later applies are accepted (the gates are recreated by the reconfiguration after reconnect).</summary>
    public void ReleaseAll()
        => ReleaseAllCore(WaitEndCause.Disconnect);

    /// <summary>Releases every waiter and permanently disables later applies and waits (fail-open on debuggee shutdown).</summary>
    public void Dispose()
    {
        _releasedPermanently = true;
        ReleaseAllCore(WaitEndCause.Shutdown);
    }

    private void ReleaseAllCore(WaitEndCause cause)
    {
        foreach (var pair in _projects)
        {
            if (_projects.TryRemove(pair.Key, out var gates))
            {
                ReleaseGates(gates.GatesByStatement, cause);
            }
        }
    }

    private static void OpenGate(Gate gate, WaitEndCause cause)
    {
        gate.ReleaseCause = cause;
        gate.Event.Set();
    }

    private static void ReleaseGates(Dictionary<int, Gate> gatesByStatement, WaitEndCause cause)
    {
        foreach (var pair in gatesByStatement)
        {
            OpenGate(pair.Value, cause);
        }
    }
}
