using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

/// <summary>Kind of the value that a TraceValueNode represents.</summary>
/// <remarks>A byte, to fit TraceValueNode in 48 bytes (the hot path allocates a node array per TraceHit; ObservationAllocationGuardTests).</remarks>
[DomainRole(DomainRole.ValueObject)]
internal enum TraceValueKind : byte
{
    Unspecified = 0,
    Null = 1,
    Primitive = 2,
    String = 3,
    Object = 4,

    // Result of an expression that returns no value (a void call).
    Void = 5
}

/// <summary>Tree node made up of the name, type, summary, and child nodes of one captured variable value.</summary>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct TraceValueNode
{
    private const int MaxStringSummaryLength = TraceValueExtent.DefaultChars;

    private static readonly TraceValueNode[] EmptyChildren = Array.Empty<TraceValueNode>();

    // What only expanded nodes and cut nodes have. Hit values (depth 0 summaries) do not have it, so it is gathered into one reference to keep the struct at 48 bytes.
    private readonly Extra? _extra;

    public TraceValueNode(string name, string typeName, string summary, TraceValueKind kind)
        : this(name, typeName, summary, kind, EmptyChildren, TraceValueEvaluationStatus.Ok)
    {
    }

    public TraceValueNode(
        string name,
        string typeName,
        string summary,
        TraceValueKind kind,
        IReadOnlyList<TraceValueNode> children,
        TraceValueEvaluationStatus evaluationStatus,
        bool isNonPublic = false,
        string childCastTypeName = "",
        bool needsCast = false)
        : this(
            name,
            typeName,
            summary,
            kind,
            children,
            evaluationStatus,
            isNonPublic,
            needsCast,
            isNodeLimited: false,
            string.IsNullOrEmpty(childCastTypeName) ? null : new Extra(childCastTypeName, null, null))
    {
    }

    private TraceValueNode(
        string name,
        string typeName,
        string summary,
        TraceValueKind kind,
        IReadOnlyList<TraceValueNode> children,
        TraceValueEvaluationStatus evaluationStatus,
        bool isNonPublic,
        bool needsCast,
        bool isNodeLimited,
        Extra? extra)
    {
        Name = name;
        TypeName = typeName;
        Summary = summary;
        Kind = kind;
        Children = children ?? EmptyChildren;
        EvaluationStatus = evaluationStatus;
        IsNonPublic = isNonPublic;
        NeedsCast = needsCast;
        IsNodeLimited = isNodeLimited;
        _extra = extra;
    }

    public string Name { get; }

    public string TypeName { get; }

    public string Summary { get; }

    public TraceValueKind Kind { get; }

    /// <summary>Child nodes. Used by the depth 1 expansion of Inspect and by the TraceHit capture after a Watch Expression is settled. Empty by default.</summary>
    public IReadOnlyList<TraceValueNode> Children { get; }

    /// <summary>Evaluation status. A node from a captured value is always Ok. Something other than Ok only when a Watch Expression is unevaluable.</summary>
    public TraceValueEvaluationStatus EvaluationStatus { get; }

    /// <summary>Whether it is an expanded child that represents a non-public member. Used by the display to group them under "Non-Public members".</summary>
    public bool IsNonPublic { get; }

    /// <summary>
    /// Type to which the expression of this node is cast in the expressions of <see cref="NeedsCast"/> children. In the form that goes directly into the cast parentheses
    /// (a C# type name, or a string literal of the CLR type name for a type that cannot be written in C#). Empty if no child needs a cast.
    /// </summary>
    public string ChildCastTypeName => _extra?.ChildCastTypeName ?? string.Empty;

    /// <summary>Whether it is an expanded child that cannot be bound to the same member with the static type of the parent expression (exists only on the actual type, or name hiding makes it another member). The child expression is built by casting the parent expression.</summary>
    public bool NeedsCast { get; }

    /// <summary>State when the value is a sequence. null if not a sequence. If elements were copied, <see cref="Children"/> are only elements (members are not mixed in).</summary>
    public TraceValueSequence? Sequence => _extra?.Sequence;

    /// <summary>Original length (number of characters) when the summary was cut by chars of the extent. null for a node that was not cut or is not the value the expression points to.</summary>
    public int? OriginalLength => _extra?.OriginalLength;

    /// <summary>The limit on the number of nodes of one value was hit, and nothing below this node was copied.</summary>
    public bool IsNodeLimited { get; }

    /// <summary>Returns a node with the child nodes added, keeping the summary of this node. childCastTypeName is <see cref="ChildCastTypeName"/>.</summary>
    public TraceValueNode WithChildren(IReadOnlyList<TraceValueNode> children, string childCastTypeName = "")
        => With(children, IsNonPublic, NeedsCast, IsNodeLimited, ExtraWith(childCastTypeName, Sequence, OriginalLength));

    public TraceValueNode WithSequence(TraceValueSequence sequence)
        => With(Children, IsNonPublic, NeedsCast, IsNodeLimited, ExtraWith(ChildCastTypeName, sequence, OriginalLength));

    public TraceValueNode AsNonPublic()
        => With(Children, isNonPublic: true, NeedsCast, IsNodeLimited, _extra);

    /// <summary>Returns a node marked as one whose child expression needs a cast of the parent.</summary>
    public TraceValueNode AsNeedingCast()
        => With(Children, IsNonPublic, needsCast: true, IsNodeLimited, _extra);

    /// <summary>Returns a node marked as one below which nothing was copied because of the limit on the number of nodes.</summary>
    public TraceValueNode AsNodeLimited()
        => With(Children, IsNonPublic, NeedsCast, isNodeLimited: true, _extra);

    private TraceValueNode With(IReadOnlyList<TraceValueNode> children, bool isNonPublic, bool needsCast, bool isNodeLimited, Extra? extra)
        => new TraceValueNode(Name, TypeName, Summary, Kind, children, EvaluationStatus, isNonPublic, needsCast, isNodeLimited, extra);

    private static Extra? ExtraWith(string childCastTypeName, TraceValueSequence? sequence, int? originalLength)
        => string.IsNullOrEmpty(childCastTypeName) && sequence == null && originalLength == null
            ? null
            : new Extra(childCastTypeName ?? string.Empty, sequence, originalLength);

    /// <summary>Factory that creates a node with a summary from a value. The TraceHit depth 0 capture and the expansion of Inspect share the summary policy.</summary>
    public static TraceValueNode From(string name, object? value) => From(name, value, MaxStringSummaryLength, keepLength: false);

    /// <summary>Creates a node with the summary copied up to maxChars characters. If cut, holds the original length (the path that applies chars of the extent to the value the expression points to).</summary>
    public static TraceValueNode From(string name, object? value, int maxChars) => From(name, value, maxChars, keepLength: true);

    private static TraceValueNode From(string name, object? value, int maxChars, bool keepLength)
    {
        if (value == null)
        {
            return new TraceValueNode(name, string.Empty, "null", TraceValueKind.Null);
        }

        if (value is TraceValueNoValue)
        {
            return new TraceValueNode(name, "System.Void", string.Empty, TraceValueKind.Void);
        }

        var type = value.GetType();
        var typeName = type.FullName ?? type.Name;

        if (value is string stringValue)
        {
            return Cut(name, typeName, stringValue, TraceValueKind.String, maxChars, keepLength);
        }

        if (IsPrimitiveSummaryType(type))
        {
            return new TraceValueNode(name, typeName, FormatPrimitiveSummary(value), TraceValueKind.Primitive);
        }

        return Cut(name, typeName, FormatObjectSummary(value, type), TraceValueKind.Object, maxChars, keepLength);
    }

    /// <summary>Factory that creates a node from the evaluation result of a Watch Expression. The expression string becomes Name, and an unevaluable result becomes a node with a reason.</summary>
    public static TraceValueNode FromEvaluation(string expression, TraceValueEvaluation evaluation)
        => FromEvaluation(expression, evaluation, MaxStringSummaryLength, keepLength: false);

    /// <summary>Creates a node from an evaluation result, with the summary copied up to maxChars characters. If cut, holds the original length.</summary>
    public static TraceValueNode FromEvaluation(string expression, TraceValueEvaluation evaluation, int maxChars)
        => FromEvaluation(expression, evaluation, maxChars, keepLength: true);

    private static TraceValueNode FromEvaluation(string expression, TraceValueEvaluation evaluation, int maxChars, bool keepLength)
    {
        if (evaluation.Status == TraceValueEvaluationStatus.Ok)
        {
            return From(expression, evaluation.Value, maxChars, keepLength);
        }

        return new TraceValueNode(
            expression,
            string.Empty,
            FormatUnevaluableSummary(evaluation),
            TraceValueKind.Unspecified,
            EmptyChildren,
            evaluation.Status);
    }

    private static string FormatUnevaluableSummary(TraceValueEvaluation evaluation)
    {
        switch (evaluation.Status)
        {
            case TraceValueEvaluationStatus.IntermediateNull:
                return "<intermediate null>";
            case TraceValueEvaluationStatus.KeyNotFound:
                return "<key not found>" + FormatDetailSuffix(evaluation.Detail);
            case TraceValueEvaluationStatus.IndexOutOfRange:
                return "<index out of range>" + FormatDetailSuffix(evaluation.Detail);
            case TraceValueEvaluationStatus.StepLimitReached:
                return "<step limit reached>" + FormatDetailSuffix(evaluation.Detail);
            default:
                return "<evaluation threw>" + FormatDetailSuffix(evaluation.Detail);
        }
    }

    // The exception message is decided by user code. Cut it at the same number of characters as a value summary (it flows on every hit).
    private static string FormatDetailSuffix(string detail)
    {
        if (string.IsNullOrEmpty(detail))
        {
            return string.Empty;
        }

        return " " + (detail.Length <= MaxStringSummaryLength ? detail : detail.Substring(0, MaxStringSummaryLength) + "…");
    }

    private static bool IsPrimitiveSummaryType(Type type)
        => type.IsPrimitive
            || type.IsEnum
            || type == typeof(decimal)
            || type == typeof(DateTime)
            || type == typeof(DateTimeOffset)
            || type == typeof(Guid);

    private static string FormatPrimitiveSummary(object value)
    {
        switch (value)
        {
            case DateTime dateTime:
                return dateTime.ToString("O", CultureInfo.InvariantCulture);
            case DateTimeOffset dateTimeOffset:
                return dateTimeOffset.ToString("O", CultureInfo.InvariantCulture);
            case IFormattable formattable:
                return formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty;
            default:
                return value.ToString() ?? string.Empty;
        }
    }

    private static string FormatObjectSummary(object value, Type type)
    {
        // For a sequence that has a count and whose ToString() says only the type name, say the count (never enumerate; only read the count)
        var countSummary = SequenceShape.Of(type).FormatCountSummary(value);
        if (countSummary != null)
        {
            return countSummary;
        }

        try
        {
            // Substituting the type name for null would make it indistinguishable from the default display of a type that does not write ToString().
            return value.ToString() ?? "<ToString() returned null>";
        }
        catch (Exception ex)
        {
            return $"<ToString() threw {ex.GetType().Name}>";
        }
    }

    private static TraceValueNode Cut(string name, string typeName, string text, TraceValueKind kind, int maxChars, bool keepLength)
    {
        if (text.Length <= maxChars)
        {
            return new TraceValueNode(name, typeName, text, kind);
        }

        // The trailing … says that it was cut. For the value the expression points to (the value chars of the extent applies to), a field also says the original length.
        // Hit values and children do not hold the length (no extra allocation on the hot path)
        var cut = text.Substring(0, maxChars) + "…";
        return !keepLength
            ? new TraceValueNode(name, typeName, cut, kind)
            : new TraceValueNode(
                name, typeName, cut, kind, EmptyChildren, TraceValueEvaluationStatus.Ok,
                isNonPublic: false, needsCast: false, isNodeLimited: false,
                new Extra(string.Empty, null, text.Length));
    }

    private sealed class Extra
    {
        public Extra(string childCastTypeName, TraceValueSequence? sequence, int? originalLength)
        {
            ChildCastTypeName = childCastTypeName;
            Sequence = sequence;
            OriginalLength = originalLength;
        }

        public string ChildCastTypeName { get; }

        public TraceValueSequence? Sequence { get; }

        public int? OriginalLength { get; }
    }
}
