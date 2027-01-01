namespace RealtimeDebugger.Observation.Public.Inspect;

/// <summary>Trace Value Extent: how much of the value the expression refers to is copied. The expression says "which value"; selecting and counting are also the role of the expression.</summary>
/// <param name="Depth">How many levels of members to copy (0 to 3). Listing elements does not count as a level. When elements are copied, counted from each element. If omitted, 1 for Inspect and 0 for Watch Expression.</param>
/// <param name="Elements">How many elements to copy from the head of the sequence the expression refers to (0 to 1000). If omitted, Inspect takes 100 only for sequences with a count, and Watch Expression 0. If written, sequences without a count are also enumerated.</param>
/// <param name="Chars">How many characters to copy of the string or summary of the value the expression refers to (1 to 65536). 256 if omitted. Summaries of children are always 256 characters.</param>
/// <remarks>
/// The Inspect request and a Watch Expression in the configuration (<see cref="Configuration.WatchExpressionDocument"/>) have it. The meaning and ranges are the same; only the numbers when omitted differ.
/// Sequences with a count are arrays and collections; those without are iterators and LINQ results (iterating them runs computation, so they are enumerated only when written).
/// If Elements is 0, the members of the sequence are copied. <see cref="InspectResponse.Extent"/> of the response is the value actually used, with omitted numbers filled in.
/// </remarks>
[Governance.ExternalShape]
public sealed record TraceValueExtent(
    int? Depth = null,
    int? Elements = null,
    int? Chars = null)
{
    /// <summary>Upper limit of <see cref="Depth"/>.</summary>
    public const int MaxDepth = 3;

    /// <summary>Upper limit of <see cref="Elements"/>.</summary>
    public const int MaxElements = 1000;

    /// <summary>Upper limit of <see cref="Chars"/>.</summary>
    public const int MaxChars = 65536;

    /// <summary>Whether all the numbers written are within range.</summary>
    public bool IsValid()
        => Depth is null or (>= 0 and <= MaxDepth)
           && Elements is null or (>= 0 and <= MaxElements)
           && Chars is null or (>= 1 and <= MaxChars);
}
