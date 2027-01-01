using System.Globalization;
using System.Text;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// Shortens a tree of recorded values to text that fits on one row of a list (hit rows and node headings in Trace Log, the right of a Code line). Details are viewed in Values.
/// A sequence is `(count) [element, …]` (`[element, …]` if the count is unknown), members are `{name=value, …}`. The same notation as the console of developer tools.
/// </summary>
/// <remarks>
/// Shows the content of only one level under the root; below that, summaries (`(count)` for a sequence). Uses only what was recorded.
/// Traverses the tree from the head, and once the character limit is reached, stops traversing and ends with `…`. The work is determined by the character limit and does not depend on the size of the recorded tree (a list draws only the visible rows).
/// </remarks>
internal static class CompactValueText
{
    /// <summary>The character limit of one expression (the same as the default `chars` of a Watch Expression. A summary-only value goes in as the text cut by the debuggee).</summary>
    public const int MaxChars = 256;

    private const string Ellipsis = "…";

    /// <summary>The compact text of a value. For a value whose content was not recorded, the same as the existing list text (a type-name-only summary becomes the short type name).</summary>
    /// <param name="maxChars">The character limit. The excess is replaced with `…` (the returned text is at most the limit + 1 characters).</param>
    public static string Of(VariableNode node, int maxChars = MaxChars)
    {
        if (!HasContent(node))
        {
            return Cut(TypeNameText.ShortSummary(node), maxChars);
        }

        var builder = new StringBuilder(Math.Min(maxChars, 64));
        return AppendContent(builder, node, level: 0, maxChars) ? builder.ToString() : Cut(builder.ToString(), maxChars);
    }

    /// <summary>Whether the content of the value (elements, or public members) was recorded.</summary>
    public static bool HasContent(VariableNode node) =>
        node.Sequence is { Status: SequenceStatus.Taken or SequenceStatus.Threw }
            ? node.Children.Count > 0 || node.Sequence.Count is not null
            : node.Children.Any(child => !child.IsNonPublic);

    // The root and one level under it show their content. False once the limit is reached (the traversal stops there).
    private static bool AppendContent(StringBuilder builder, VariableNode node, int level, int maxChars)
    {
        if (node.Sequence is { Status: SequenceStatus.Taken or SequenceStatus.Threw } sequence)
        {
            if (sequence.Count is { } count)
            {
                builder.Append('(').Append(count.ToString("N0", CultureInfo.InvariantCulture)).Append(')');
                if (node.Children.Count == 0)
                {
                    return builder.Length <= maxChars;
                }

                builder.Append(' ');
            }

            builder.Append('[');
            for (var i = 0; i < node.Children.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(", ");
                }

                if (!AppendChild(builder, node.Children[i], level, maxChars))
                {
                    return false;
                }
            }

            // Elements that could not all be recorded (stopped at the limit, or the enumeration threw an exception).
            if (sequence.More || sequence.Status == SequenceStatus.Threw || (sequence.Count is { } total && total > node.Children.Count))
            {
                builder.Append(node.Children.Count > 0 ? ", " + Ellipsis : Ellipsis);
            }

            builder.Append(']');
            return builder.Length <= maxChars;
        }

        builder.Append('{');
        var first = true;
        foreach (var child in node.Children)
        {
            // Non-public members are under "Non-Public members" in Values. One row has only the public ones.
            if (child.IsNonPublic)
            {
                continue;
            }

            if (!first)
            {
                builder.Append(", ");
            }

            first = false;
            builder.Append(child.Name).Append('=');
            if (!AppendChild(builder, child, level, maxChars))
            {
                return false;
            }
        }

        if (node.IsNodeLimited)
        {
            builder.Append(first ? Ellipsis : ", " + Ellipsis);
        }

        builder.Append('}');
        return builder.Length <= maxChars;
    }

    // Child: shows its content if directly under the root; below that, a summary (the count for a sequence).
    private static bool AppendChild(StringBuilder builder, VariableNode child, int parentLevel, int maxChars)
    {
        if (builder.Length > maxChars)
        {
            return false;
        }

        if (parentLevel == 0 && HasContent(child))
        {
            return AppendContent(builder, child, parentLevel + 1, maxChars);
        }

        builder.Append(child.Sequence is { Count: { } count } ? "(" + count.ToString("N0", CultureInfo.InvariantCulture) + ")" : TypeNameText.ShortSummary(child));
        return builder.Length <= maxChars;
    }

    private static string Cut(string text, int maxChars) => text.Length <= maxChars ? text : text[..maxChars] + Ellipsis;
}
