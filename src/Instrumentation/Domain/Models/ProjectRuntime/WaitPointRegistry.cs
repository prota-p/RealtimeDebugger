using System;
using System.Collections.Generic;
using System.Threading;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Implementation part of ProjectRuntimeState. Holds the applied values of WaitPoints (Wait milliseconds per statement) as immutable state.</summary>
/// <remarks>
/// The state is replaced as a whole by copy-on-write when configuration is applied (the same way as <see cref="TracepointRegistry"/>).
/// The hot path only reads the state reference once and reads the array, and while there are no WaitPoints at all, the early return on HasAny avoids even the array access.
/// Applying assumes serial processing on the receive loop (single-writer) (inspect-and-waitpoint.md「configuration 適用の single-writer 不変条件」).
/// This only holds the values for the wait decision; the release gates (waiting and release of threads) are handled by WaitPointGateController in Application.
/// </remarks>
[DomainRole(DomainRole.AggregatePart)]
internal sealed class WaitPointRegistry
{
    private readonly int _statementCount;

    private State _state;

    public WaitPointRegistry(int statementCount)
    {
        if (statementCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(statementCount), "Statement count must be non-negative.");
        }

        _statementCount = statementCount;
        _state = new State(new int[statementCount], hasAny: false);
    }

    /// <summary>Applies a WaitPoint configuration snapshot by replacement. Empty entries mean clearing everything.</summary>
    /// <remarks>Assumes single-writer. An out-of-range StatementId is already unbound on the debugger side, so it is ignored defensively.</remarks>
    public void ApplySnapshot(IReadOnlyList<WaitPointRuntimeEntry> entries)
    {
        if (entries == null)
        {
            throw new ArgumentNullException(nameof(entries));
        }

        var waitMilliseconds = new int[_statementCount];
        var hasAny = false;
        foreach (var entry in entries)
        {
            if ((uint)entry.StatementId >= (uint)_statementCount || entry.WaitMilliseconds == 0)
            {
                continue;
            }

            waitMilliseconds[entry.StatementId] = entry.WaitMilliseconds;
            hasAny = true;
        }

        Volatile.Write(ref _state, new State(waitMilliseconds, hasAny));
    }

    /// <summary>Returns the applied WaitPoint value of a statement. 0 = no WaitPoint, <see cref="Timeout.Infinite"/> = indefinite, positive = finite milliseconds.</summary>
    public int GetWaitMilliseconds(int statementId)
    {
        var state = Volatile.Read(ref _state);
        if (!state.HasAny || (uint)statementId >= (uint)state.WaitMilliseconds.Length)
        {
            return 0;
        }

        return state.WaitMilliseconds[statementId];
    }

    /// <summary>State that bundles the array of Wait milliseconds and "whether there is any configuration at all". Not modified after construction.</summary>
    private sealed class State
    {
        public State(int[] waitMilliseconds, bool hasAny)
        {
            WaitMilliseconds = waitMilliseconds;
            HasAny = hasAny;
        }

        public int[] WaitMilliseconds { get; }

        public bool HasAny { get; }
    }
}

/// <summary>One entry of a WaitPoint configuration snapshot. WaitMilliseconds is 0 = none, <see cref="Timeout.Infinite"/> = indefinite, positive = finite milliseconds.</summary>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct WaitPointRuntimeEntry
{
    public WaitPointRuntimeEntry(int statementId, int waitMilliseconds)
    {
        StatementId = statementId;
        WaitMilliseconds = waitMilliseconds;
    }

    public int StatementId { get; }

    public int WaitMilliseconds { get; }
}
