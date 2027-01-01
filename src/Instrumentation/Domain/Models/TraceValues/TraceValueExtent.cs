using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

/// <summary>Trace Value Extent: how much of the value that an expression points to is copied.</summary>
/// <remarks>
/// The expression says "which value", and the extent says "how far to copy that value" (selecting and counting are the role of the expression).
/// null for Elements means "not written": only sequences that have a count are copied, up to the default number (sequences without a count are not enumerated, because enumeration runs computation).
/// The limits have already been validated on the debugger side.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct TraceValueExtent
{
    /// <summary>Number of levels when depth is not written for an Inspect.</summary>
    public const int InspectDefaultDepth = 1;

    /// <summary>Number of elements copied from a sequence that has a count when elements is not written for an Inspect.</summary>
    public const int InspectDefaultElements = 100;

    /// <summary>Number of characters when chars is not written (summaries of children always use this number).</summary>
    public const int DefaultChars = 256;

    /// <summary>Limit on the number of nodes created from one value. A brake on growth from multiplying the numbers of the extent.</summary>
    public const int MaxNodes = 1000;

    public TraceValueExtent(int depth, int? elements, int chars)
    {
        Depth = depth;
        Elements = elements;
        Chars = chars;
    }

    /// <summary>How many levels of members to copy. Listing elements does not count as a level.</summary>
    public int Depth { get; }

    /// <summary>How many elements, from the start, to copy of the sequence that the expression points to. null means "not written".</summary>
    public int? Elements { get; }

    /// <summary>How many characters to copy of the string or summary of the value that the expression points to.</summary>
    public int Chars { get; }

    /// <summary>The extent when nothing is written for an Inspect.</summary>
    public static TraceValueExtent InspectDefault => new TraceValueExtent(InspectDefaultDepth, null, DefaultChars);

    /// <summary>Fills missing numbers with the Inspect defaults.</summary>
    public static TraceValueExtent ForInspect(int? depth, int? elements, int? chars)
        => new TraceValueExtent(depth ?? InspectDefaultDepth, elements, chars ?? DefaultChars);

    /// <summary>The extent when nothing is written for a Watch Expression (summary only; neither members nor elements are copied).</summary>
    public static TraceValueExtent WatchDefault => new TraceValueExtent(0, 0, DefaultChars);

    /// <summary>Fills missing numbers with the Watch Expression defaults (copied on every hit, so a sequence is not enumerated unless written).</summary>
    public static TraceValueExtent ForWatch(int? depth, int? elements, int? chars)
        => new TraceValueExtent(depth ?? 0, elements ?? 0, chars ?? DefaultChars);

    /// <summary>Whether it is summary only (the same as the Watch Expression default).</summary>
    public bool IsSummaryOnly => Depth == 0 && Elements == 0 && Chars == DefaultChars;

    /// <summary>Returns an extent with the number of elements actually copied decided (the form returned in the response as "the extent used").</summary>
    public TraceValueExtent WithElements(int elements) => new TraceValueExtent(Depth, elements, Chars);
}
