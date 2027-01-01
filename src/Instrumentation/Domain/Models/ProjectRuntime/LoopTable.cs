using System;
using System.Collections.Generic;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Implementation part of ProjectRuntimeState. Holds the loop table of the Instrumentation Map in a form for lookup on a hit, and creates iteration nodes.</summary>
/// <remarks>Does not change after creation. The slot position is derived from the rule that the loops of the same method are listed consecutively in the table of the Map.</remarks>
[DomainRole(DomainRole.AggregatePart)]
internal sealed class LoopTable
{
    private readonly int[] _loopOfStatement;
    private readonly int[] _entryOfStatement;
    private readonly int[] _parentOfLoop;
    private readonly int[] _headOfLoop;
    private readonly int[] _slotOfLoop;

    public LoopTable(ProjectInstrumentationMap map)
    {
        if (map == null)
        {
            throw new ArgumentNullException(nameof(map));
        }

        var statements = map.StatementMappings;
        _loopOfStatement = new int[statements.Count];
        _entryOfStatement = new int[statements.Count];
        for (var statementId = 0; statementId < statements.Count; statementId++)
        {
            _loopOfStatement[statementId] = statements[statementId].LoopId;
            _entryOfStatement[statementId] = statements[statementId].ExecutionNodeEntryStatementId;
        }

        var loops = map.LoopMappings;
        _parentOfLoop = new int[loops.Count];
        _headOfLoop = new int[loops.Count];
        _slotOfLoop = new int[loops.Count];
        var firstOfMethod = 0;
        for (var loopId = 0; loopId < loops.Count; loopId++)
        {
            _parentOfLoop[loopId] = loops[loopId].ParentLoopId;
            _headOfLoop[loopId] = loops[loopId].HeadStatementId;
            if (loopId > 0 && EntryOfLoop(statements, loops[loopId]) != EntryOfLoop(statements, loops[loopId - 1]))
            {
                firstOfMethod = loopId;
            }

            _slotOfLoop[loopId] = loopId - firstOfMethod;
        }
    }

    /// <summary>The node a hit points to. If <paramref name="current"/> is the node of the statement's method and the statement is inside a loop, the current iteration node (created if there is none). Otherwise <paramref name="current"/> as is.</summary>
    /// <remarks>Never reads the slots of another method's node. For a loop whose head has not been passed yet, attaches to the outside.</remarks>
    public ExecutionNode? ResolveHitNode(int statementId, ExecutionNode? current, ProjectRuntimeState project)
    {
        if (current == null || (uint)statementId >= (uint)_loopOfStatement.Length)
        {
            return current;
        }

        var loopId = _loopOfStatement[statementId];
        if (loopId < 0)
        {
            return current;
        }

        var slots = current.Loops;
        if (slots == null || !ReferenceEquals(current.Project, project) || current.EntryStatementId != _entryOfStatement[statementId])
        {
            return current;
        }

        return IterationNode(current, slots, loopId);
    }

    /// <summary>Parent for the node of a method called from inside <paramref name="current"/>. The current iteration node of the current loop (created if there is none). <paramref name="current"/> if outside any loop.</summary>
    /// <remarks>
    /// The node of an iterator created inside the head statement of a loop (<paramref name="ofIterator"/>) is attached to the outside of that loop.
    /// The head statement advances the same iterator on every iteration, so making it a child of the first iteration would make resumptions in later iterations also appear under that iteration.
    /// </remarks>
    public ExecutionNode ResolveChildParent(ExecutionNode current, bool ofIterator)
    {
        var slots = current.Loops;
        if (slots == null || slots.Length == 0)
        {
            return current;
        }

        var mark = slots[slots.Length - 1].Iteration;
        var loopId = (int)(mark < 0 ? -mark : mark) - 1;
        if ((uint)loopId >= (uint)_parentOfLoop.Length)
        {
            return current;
        }

        if (mark < 0 && ofIterator)
        {
            loopId = _parentOfLoop[loopId];
            if (loopId < 0)
            {
                return current;
            }
        }

        return IterationNode(current, slots, loopId);
    }

    private ExecutionNode IterationNode(ExecutionNode methodNode, LoopSlot[] slots, int loopId)
    {
        var parentLoopId = _parentOfLoop[loopId];
        var slot = _slotOfLoop[loopId];
        if ((uint)slot >= (uint)(slots.Length - 1) || slots[slot].Iteration == 0)
        {
            return parentLoopId < 0 ? methodNode : IterationNode(methodNode, slots, parentLoopId);
        }

        if (slots[slot].Node is { } existing)
        {
            return existing;
        }

        var parent = parentLoopId < 0 ? methodNode : IterationNode(methodNode, slots, parentLoopId);
        var created = new ExecutionNode(parent, methodNode.Project, _headOfLoop[loopId], Environment.CurrentManagedThreadId, slots[slot].Iteration);
        slots[slot].Node = created;
        return created;
    }

    private static int EntryOfLoop(IReadOnlyList<StatementMapping> statements, LoopMapping loop)
        => statements[loop.HeadStatementId].ExecutionNodeEntryStatementId;
}
