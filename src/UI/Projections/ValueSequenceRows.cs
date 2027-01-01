using System.Globalization;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Inspect;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The content of the status row after the elements of a sequence (`100 of 2,340 elements`, `Not enumerated`, an enumeration failure).</summary>
/// <param name="Of">The expression of the sequence (`Read` reads this expression again with the number written in `elements`).</param>
/// <param name="State">The state of the sequence in the response.</param>
/// <param name="Shown">The number of copied elements (0 if not enumerated).</param>
/// <param name="IsRecorded">Whether the sequence was recorded at the time of the hit. It cannot be read again, so it has no number field and no `Read`.</param>
public sealed record SequenceStatusRow(string Of, SequenceState State, int Shown, bool IsRecorded = false);

/// <summary>How the children of a recorded sequence (a value whose elements were copied at the time of the hit) are ordered. The value trees of Values and Trace Log take the same form.</summary>
internal static class RecordedSequence
{
    /// <summary>Whether it is a sequence whose elements were copied (copied, or the enumeration threw midway). If so, the children are only elements.</summary>
    public static bool IsTaken(VariableNode node, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SequenceState? sequence)
    {
        sequence = node.Sequence is { Status: SequenceStatus.Taken or SequenceStatus.Threw } taken ? taken : null;
        return sequence is not null;
    }

    /// <summary>Whether to place a status row after the elements: not everything could be recorded (there are more, the enumeration threw). Not placed if everything was recorded.</summary>
    public static bool HasStatusRow(SequenceState sequence) => sequence.More || sequence.Status == SequenceStatus.Threw;
}

/// <summary>The text of the rows in the value tree that are not values (the pane passes it from <c>IUiText</c>).</summary>
/// <param name="NonPublicMembers">The group that gathers the non-public members.</param>
/// <param name="RawView">The group of the members of the sequence itself.</param>
public sealed record ValueTreeLabels(string NonPublicMembers, string RawView);

/// <summary>The number field of the status row (how many elements of the sequence to read from the head).</summary>
internal static class SequenceElements
{
    /// <summary>The initial number in the field for a sequence that is not enumerated.</summary>
    public const int NotEnumeratedInitial = 100;

    /// <summary>The initial number in the field: if the count is within the limit, the count (all of them); if it exceeds the limit or is unknown, twice the current number (up to the limit). 100 if not enumerated.</summary>
    public static int Initial(SequenceStatusRow row) => row.State switch
    {
        { Count: { } count } when count <= TraceValueExtent.MaxElements => (int)Math.Max(1, count),
        { Status: SequenceStatus.NotTaken } => NotEnumeratedInitial,
        _ => Math.Clamp(row.Shown * 2, 1, TraceValueExtent.MaxElements),
    };

    /// <summary>Reads the text of the field as a number. False unless it is an integer from 1 to the limit (`,` as a digit separator is allowed).</summary>
    public static bool TryParse(string? draft, out int elements) =>
        int.TryParse(draft?.Trim(), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out elements)
        && elements is >= 1 and <= TraceValueExtent.MaxElements;
}

/// <summary>Whether a string value is cut, and its body without the cut mark (`View text…` of Values).</summary>
internal static class ValueTextCut
{
    // The debuggee cuts values that are not pointed to by an expression (children, Locals) at 256 characters, appends `…` at the end, and does not keep the original length. A value pointed to by an expression keeps the original length if cut.
    private const int SummaryChars = 256;

    /// <summary>Whether it is cut: it has the original length, or has the form of 256 characters + `…`.</summary>
    public static bool IsCut(string text, int? originalLength) =>
        originalLength is not null || (text.Length == SummaryChars + 1 && text[^1] == '…');

    /// <summary>If cut, the body without the trailing `…` (the number of characters is counted by this length).</summary>
    public static string Body(string text, bool isCut) => isCut && text.Length > 0 && text[^1] == '…' ? text[..^1] : text;
}
