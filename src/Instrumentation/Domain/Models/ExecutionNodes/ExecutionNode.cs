using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;

/// <summary>One Execution Node in the debuggee (one call of a method, one state machine, or one iteration of a loop inside them). References to parents form a tree.</summary>
/// <remarks>
/// The contents are not exposed to generated code (the entry of the wrapper returns it, and it is only passed to the exit and to the call that advances the iteration).
/// The number and the "sent mark" are touched only by the sending thread (a node first gets a number when the parents are followed from a hit being sent).
/// The loop slots (<see cref="Loops"/>) are a scratchpad touched only by the thread executing the node, and are not sent.
/// </remarks>
[DomainRole(DomainRole.Entity)]
public sealed class ExecutionNode
{
    /// <summary>The root, which represents "no node". Not sent (its number is 0 = no parent).</summary>
    internal static readonly ExecutionNode Root = new ExecutionNode();

    private ExecutionNode()
    {
        Parent = null!;
        Project = null!;
    }

    internal ExecutionNode(ExecutionNode parent, ProjectRuntimeState project, int entryStatementId, int threadId, long iteration = 0)
    {
        Parent = parent;
        Project = project;
        EntryStatementId = entryStatementId;
        ThreadId = threadId;
        Iteration = iteration;
    }

    /// <summary>For a method node, the current iteration node of the node that was executing on that thread on entry (that node itself if outside any loop; <see cref="Root"/> if no parent). For an iteration node, the iteration node of the outer loop, or the method node.</summary>
    internal ExecutionNode Parent { get; }

    internal ProjectRuntimeState Project { get; }

    /// <summary>The entry statement for a method node. The head statement of the loop for an iteration node.</summary>
    internal int EntryStatementId { get; }

    internal int ThreadId { get; }

    /// <summary>Iteration number of an iteration node (from 1). 0 for a method node.</summary>
    internal long Iteration { get; }

    /// <summary>Slots of a method node, one per loop. The last one is the "current loop" (<see cref="LoopSlot.Iteration"/> holds the loop number in the Map + 1; 0 is outside any loop; the sign is inverted while at the head statement). null until a loop head is first passed.</summary>
    internal LoopSlot[]? Loops;

    /// <summary>Remembers the current loop (the loop number in the Map). -1 outside any loop. Does nothing if there are no slots yet (stays outside any loop).</summary>
    internal void SetCurrentLoop(int loopId)
    {
        var loops = Loops;
        if (loops != null)
        {
            loops[loops.Length - 1].Iteration = loopId + 1;
        }
    }

    /// <summary>Remembers the current loop as being at its head statement (stored as a negative value). Does nothing if there are no slots yet.</summary>
    /// <remarks>A mark for attaching the node of an iterator created inside the head statement to the outside of the loop, not to that iteration.</remarks>
    internal void SetCurrentLoopAtHead(int loopId)
    {
        var loops = Loops;
        if (loops != null)
        {
            loops[loops.Length - 1].Iteration = -(loopId + 1L);
        }
    }

    /// <summary>Parent for the node of a method called from inside this node. Inside a loop, the current iteration node (created if there is none); outside, this node.</summary>
    /// <param name="ofIterator">Whether the child is the node of an iterator. The node of an iterator created inside the head statement of a loop is attached to the outside of that loop.</param>
    internal ExecutionNode ParentForChild(bool ofIterator) => Loops == null ? this : Project.ResolveChildParent(this, ofIterator);

    /// <summary>A loop head was passed. Also resets the slots of the inner loops (the <paramref name="descendantCount"/> ones that follow immediately after).</summary>
    /// <remarks>Called from inside user code, so it does not throw even for a number that points outside the slots.</remarks>
    internal void AdvanceLoop(int slot, int loopCount, int descendantCount)
    {
        var loops = Loops ??= new LoopSlot[loopCount + 1];
        var last = (uint)(loops.Length - 1);
        if ((uint)slot >= last || (uint)(slot + descendantCount) >= last)
        {
            return;
        }

        loops[slot].Iteration++;
        loops[slot].Node = null;
        for (var inner = slot + 1; inner <= slot + descendantCount; inner++)
        {
            loops[inner] = default;
        }
    }

    /// <summary>Number unique within the run. 0 means not sent yet.</summary>
    internal long Id;

    /// <summary>Mark of the period in which it was last sent.</summary>
    internal long SentStamp;
}

/// <summary>Slot for one loop, held by a method node.</summary>
[DomainRole(DomainRole.ValueObject)]
internal struct LoopSlot
{
    /// <summary>Number of times the head was passed.</summary>
    public long Iteration;

    /// <summary>Node of the current iteration. null until it is needed in that iteration.</summary>
    public ExecutionNode? Node;
}
