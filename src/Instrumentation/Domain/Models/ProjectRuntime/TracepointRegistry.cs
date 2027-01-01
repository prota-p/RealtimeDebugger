using System;
using System.Collections.Generic;
using System.Threading;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Protocol.Messages.Encoding;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Implementation part of ProjectRuntimeState. Holds the enabled flags of Tracepoints and the activation epoch of each statement as immutable state.</summary>
/// <remarks>
/// The state is an immutable object that bundles the enabled bits and the epochs, replaced as a whole by copy-on-write
/// when configuration is applied. The TraceHit hot path only reads the state reference once and reads enabled / epoch.
/// Applying assumes serial processing on the receive loop (single-writer), and the plain build without CAS + the <see cref="Volatile"/>
/// write depend on this assumption (inspect-and-waitpoint.md「configuration 適用の single-writer 不変条件」).
/// The epoch is an int because it is used only for the equality check "was this entry created in the current enabled period of the Tracepoint".
/// </remarks>
[DomainRole(DomainRole.AggregatePart)]
internal sealed class TracepointRegistry
{
    private readonly int _statementCount;

    private State _state;

    public TracepointRegistry(int statementCount)
    {
        if (statementCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(statementCount), "Statement count must be non-negative.");
        }

        _statementCount = statementCount;
        _state = new State(new StatementFlagBuffer(statementCount), new StatementFlagBuffer(statementCount), new int[statementCount]);
    }

    /// <summary>Applies a Tracepoint configuration snapshot and returns the statements whose enabled state changed (= whose epoch was advanced). The caller immediately clears their stale snapshots.</summary>
    /// <param name="enabledBits">Tracepoints that are on.</param>
    /// <param name="localsNotRecordedBits">Tracepoints that do not record Locals. Switching whether to record does not advance the epoch (the value array read by Inspect is kept either way).</param>
    /// <remarks>Assumes single-writer (serial processing on the receive loop). The epoch of a statement that stays enabled across a configuration is kept.</remarks>
    public IReadOnlyList<int> ApplySnapshot(IReadOnlyList<int> enabledBits, IReadOnlyList<int> localsNotRecordedBits)
    {
        if (enabledBits == null)
        {
            throw new ArgumentNullException(nameof(enabledBits));
        }

        if (localsNotRecordedBits == null)
        {
            throw new ArgumentNullException(nameof(localsNotRecordedBits));
        }

        var oldState = _state;
        var newFlags = new StatementFlagBuffer(_statementCount);
        newFlags.ApplySnapshot(enabledBits);
        var newLocalsNotRecorded = new StatementFlagBuffer(_statementCount);
        newLocalsNotRecorded.ApplySnapshot(localsNotRecordedBits);

        var oldWords = oldState.Flags.ToArray();
        var newWords = newFlags.ToArray();
        var changedWords = new int[newWords.Length];
        for (var i = 0; i < changedWords.Length; i++)
        {
            changedWords[i] = oldWords[i] ^ newWords[i];
        }

        var changedStatements = new List<int>();
        foreach (var statementId in StatementFlagBuffer.EnumerateSetBits(changedWords, _statementCount))
        {
            changedStatements.Add(statementId);
        }

        var newEpochs = (int[])oldState.Epochs.Clone();
        foreach (var statementId in changedStatements)
        {
            // int wraparound is accepted (the epoch is used only for equality checks)
            newEpochs[statementId] = unchecked(newEpochs[statementId] + 1);
        }

        Volatile.Write(ref _state, new State(newFlags, newLocalsNotRecorded, newEpochs));
        return changedStatements;
    }

    public bool IsEnabled(int statementId) => Volatile.Read(ref _state).Flags.IsSet(statementId);

    public bool TryGetEnabledEpoch(int statementId, out int epoch) => TryGetEnabled(statementId, out epoch, out _);

    /// <summary>Returns true if the statement is enabled, and returns the current activation epoch and whether to record Locals from the same version. The capture reads this only once, before publish.</summary>
    public bool TryGetEnabled(int statementId, out int epoch, out bool recordsLocals)
    {
        var state = Volatile.Read(ref _state);
        if (!state.Flags.IsSet(statementId))
        {
            epoch = 0;
            recordsLocals = false;
            return false;
        }

        epoch = state.Epochs[statementId];
        recordsLocals = !state.LocalsNotRecorded.IsSet(statementId);
        return true;
    }

    /// <summary>State that bundles the enabled bits, the bits for not recording Locals, and the activation epochs. Not modified after construction.</summary>
    private sealed class State
    {
        public State(StatementFlagBuffer flags, StatementFlagBuffer localsNotRecorded, int[] epochs)
        {
            Flags = flags;
            LocalsNotRecorded = localsNotRecorded;
            Epochs = epochs;
        }

        /// <summary>Enabled bits settled at construction. Used read-only, on the assumption that they are never mutated afterwards.</summary>
        public StatementFlagBuffer Flags { get; }

        /// <summary>Bits for not recording Locals, settled at construction.</summary>
        public StatementFlagBuffer LocalsNotRecorded { get; }

        public int[] Epochs { get; }
    }
}
