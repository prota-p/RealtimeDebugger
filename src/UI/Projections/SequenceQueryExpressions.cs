using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// Expressions built from the row of a sequence value (`Inspect last 10 elements` and `Inspect count` in the list of value operations). The screen only builds the expression; reading goes the same way as the Inspect field.
/// </summary>
/// <remarks>
/// <c>TakeLast</c> and <c>Count</c> attach to <c>IEnumerable&lt;T&gt;</c>. When they do not attach to the static type of the expression (a variable of type <c>object</c>, an untyped sequence),
/// the cast type the debuggee sent for the child expressions and the <c>Cast&lt;object&gt;()</c> of the element names are used as is (the same rule as for element expressions).
/// For a node without children the cast is unknown, and the expression may be rejected as is (the reason appears in the Inspect result row).
/// </remarks>
internal static class SequenceQueryExpressions
{
    /// <summary>The number of elements taken by `Inspect last 10 elements`. To change it, rewrite the number in the expression placed in the field.</summary>
    public const int LastElements = 10;

    private const string UntypedPrefix = "Cast<object>().";

    /// <summary>The expression that takes the last <see cref="LastElements"/> elements.</summary>
    public static string Last(string expression, VariableNode node) => Owner(expression, node) + ".TakeLast(" + LastElements + ")";

    public static string Count(string expression, VariableNode node) => Owner(expression, node) + ".Count()";

    /// <summary>Whether it is a sequence whose count is unknown (counting with <c>Count()</c> is meaningful. For a sequence that has a count, the summary already shows it).</summary>
    public static bool IsCountUnknown(VariableNode node) => node.Sequence is { Count: null };

    private static string Owner(string expression, VariableNode node)
    {
        var owner = node.ChildCastTypeName.Length > 0 && node.Children.Any(child => child.NeedsCast)
            ? "((" + node.ChildCastTypeName + ")" + expression + ")"
            : Postfixable(expression);
        return node.Children.Any(child => child.Name.StartsWith(UntypedPrefix, StringComparison.Ordinal)) ? owner + ".Cast<object>()" : owner;
    }

    // Wraps in parentheses (`a ?? b`, `(T)x`, `-x`) unless the form allows appending `.` (a chain of names, `.`, and the brackets of indexers and calls). Doubtful forms are wrapped.
    private static string Postfixable(string expression)
    {
        var depth = 0;
        for (var i = 0; i < expression.Length; i++)
        {
            var c = expression[i];
            if (c is '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth--;
                // A name right after closing the leading parenthesis is a cast (`(T)x`).
                if (depth == 0 && i + 1 < expression.Length && expression[i + 1] is not ('.' or '[' or '('))
                {
                    return "(" + expression + ")";
                }
            }
            else if (depth == 0 && !(char.IsLetterOrDigit(c) || c is '_' or '.'))
            {
                return "(" + expression + ")";
            }
            else if (depth > 0 && c is '"' or '\'')
            {
                // Parentheses inside a string cannot be counted, so wrap.
                return "(" + expression + ")";
            }
        }

        return expression;
    }
}
