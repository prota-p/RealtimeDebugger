using System;
using System.Collections.Generic;
using System.Threading;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages.Encoding;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Implementation part of ProjectRuntimeState. Holds the marks for "does the method with this entry statement have a Tracepoint or WaitPoint".</summary>
/// <remarks>
/// The Tracepoint and WaitPoint configurations are applied separately, so the last configuration of each is remembered, and the combined marks are rebuilt every time either is applied.
/// The readers are the entries of all methods, and they take no lock. They may read the array from before a swap (by rule, a call at the moment of the switch does not become a node).
/// </remarks>
[DomainRole(DomainRole.AggregatePart)]
internal sealed class ExecutionNodeEntryRegistry
{
    private static readonly int[] NoStatements = Array.Empty<int>();

    private readonly IReadOnlyList<StatementMapping> _statements;

    // Protects: the two configurations that arrived last, and the swap of the marks built from them (these come from the receive loop and from the thread of the disconnect notification).
    private readonly object _configurationGate = new object();
    private int[] _tracepointEnabledBits = NoStatements;
    private int[] _waitPointStatementIds = NoStatements;

    private bool[] _isEntry;

    public ExecutionNodeEntryRegistry(IReadOnlyList<StatementMapping> statements)
    {
        _statements = statements ?? throw new ArgumentNullException(nameof(statements));
        _isEntry = new bool[statements.Count];
    }

    public void ApplyTracepointSnapshot(IReadOnlyList<int> enabledBits)
    {
        if (enabledBits == null)
        {
            throw new ArgumentNullException(nameof(enabledBits));
        }

        var copy = new int[enabledBits.Count];
        for (var i = 0; i < copy.Length; i++)
        {
            copy[i] = enabledBits[i];
        }

        lock (_configurationGate)
        {
            _tracepointEnabledBits = copy;
            Rebuild();
        }
    }

    /// <summary>Entries that do not wait (0 ms) are not counted.</summary>
    public void ApplyWaitPointSnapshot(IReadOnlyList<WaitPointRuntimeEntry> entries)
    {
        if (entries == null)
        {
            throw new ArgumentNullException(nameof(entries));
        }

        var statementIds = new List<int>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry.WaitMilliseconds != 0)
            {
                statementIds.Add(entry.StatementId);
            }
        }

        lock (_configurationGate)
        {
            _waitPointStatementIds = statementIds.Count == 0 ? NoStatements : statementIds.ToArray();
            Rebuild();
        }
    }

    /// <summary>Whether the method with that entry statement has a Tracepoint or WaitPoint. false if out of range.</summary>
    public bool IsEntry(int entryStatementId)
    {
        var isEntry = _isEntry;
        return (uint)entryStatementId < (uint)isEntry.Length && isEntry[entryStatementId];
    }

    private void Rebuild()
    {
        var next = new bool[_statements.Count];
        foreach (var statementId in StatementFlagBuffer.EnumerateSetBits(_tracepointEnabledBits, _statements.Count))
        {
            Mark(next, statementId);
        }

        foreach (var statementId in _waitPointStatementIds)
        {
            Mark(next, statementId);
        }

        Volatile.Write(ref _isEntry, next);
    }

    private void Mark(bool[] isEntry, int statementId)
    {
        if ((uint)statementId >= (uint)_statements.Count)
        {
            return;
        }

        var entry = _statements[statementId].ExecutionNodeEntryStatementId;
        if ((uint)entry < (uint)isEntry.Length)
        {
            isEntry[entry] = true;
        }
    }
}
