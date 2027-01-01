using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Trace;

/// <summary>One birth of an Execution Node (one call of a method that has a Tracepoint, or one iteration of a loop in it). Following the parent numbers gives the Execution Tree.</summary>
/// <param name="BuildId">Build of the method that became the node.</param>
/// <param name="NodeId">Number of the node (unique within the run; from 1).</param>
/// <param name="ParentNodeId">Number of the parent node. For a method node, the node running on that thread on entry (may be a node of another project). For an iteration node, the outer loop's iteration node or the method node. 0 means no parent.</param>
/// <param name="EntryStatementId">For a method node, the entry statement of the method that became the node. For an iteration node, the head statement of the loop.</param>
/// <param name="ThreadId">Thread that entered (for an iteration node, the thread of the first hit in that iteration).</param>
/// <param name="Iteration">Iteration number of an iteration node (from 1). 0 for a method node.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public readonly record struct ExecutionNodeEntry(
    Guid BuildId,
    long NodeId,
    long ParentNodeId,
    int EntryStatementId,
    int ThreadId,
    long Iteration = 0);
