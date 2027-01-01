using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

/// <summary>State of a value viewed as a sequence.</summary>
[DomainRole(DomainRole.ValueObject)]
internal enum TraceValueSequenceStatus : byte
{
    /// <summary>It is a sequence, but its elements were not copied.</summary>
    NotTaken = 1,

    /// <summary>The elements were copied (the children of the node are the elements).</summary>
    Taken = 2,

    /// <summary>The enumeration threw an exception (what could be copied remains in the children).</summary>
    Threw = 3
}

/// <summary>Information a node holds when the value is a sequence (array, collection, iterator). That it was cut is said here, not in the text.</summary>
[DomainRole(DomainRole.ValueObject)]
internal sealed class TraceValueSequence
{
    public TraceValueSequence(TraceValueSequenceStatus status, long? count, bool more, string detail = "")
    {
        Status = status;
        Count = count;
        More = more;
        Detail = detail ?? string.Empty;
    }

    public TraceValueSequenceStatus Status { get; }

    /// <summary>Total count. Present only for sequences that have a count and sequences that could be copied to the end.</summary>
    public long? Count { get; }

    /// <summary>There are more elements after the copied ones.</summary>
    public bool More { get; }

    /// <summary>Reason when Threw (the exception type, and at which element).</summary>
    public string Detail { get; }
}
