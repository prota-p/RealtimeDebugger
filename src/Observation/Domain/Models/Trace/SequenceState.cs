using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Trace;

/// <summary>State of a value seen as a sequence.</summary>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum SequenceStatus
{
    /// <summary>The state is unknown (version mismatch).</summary>
    Unspecified = 0,

    /// <summary>It is a sequence, but its elements were not copied.</summary>
    NotTaken = 1,

    /// <summary>The elements were copied (the Children of the node are the elements).</summary>
    Taken = 2,

    /// <summary>The enumeration threw an exception (what could be copied remains in Children).</summary>
    Threw = 3
}

/// <summary>Information a node has when its value is a sequence (array, collection, iterator). Truncation is stated here, not in the text.</summary>
/// <param name="Status">Whether the elements were copied.</param>
/// <param name="Count">Total count. Only sequences that have a count and sequences copied to the end have it (null if unknown).</param>
/// <param name="More">There are more elements after the copied ones.</param>
/// <param name="Detail">The reason when Status is Threw (the exception type, and at which element). Empty otherwise.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public sealed record SequenceState(
    SequenceStatus Status,
    long? Count,
    bool More,
    string Detail = "");
