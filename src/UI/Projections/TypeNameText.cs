using System.Text;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// Recognizes a value summary that is only a type name (a type that does not write `ToString()`), and gives short type names.
/// Summaries that are only a type name are shortened in list rows (Trace Log, the latest values at the right of Code lines). The type name field of the value trees (Values, opened hits in Trace Log) also shows the short name.
/// In both, the full name is on hover (ui/overview.md「Layer 2 の重ね描き」, ui/trace-log.md「行」).
/// </summary>
internal static class TypeNameText
{
    /// <summary>Whether the summary is the default string of the type. The type name is the full name, and a generic type is compared with the `ToString()` form (arguments enclosed in `[...]`).</summary>
    public static bool IsTypeNameOnly(VariableNode node)
    {
        if (node.Kind != VariableKind.Object || node.TypeName.Length == 0 || node.Summary.Length == 0)
        {
            return false;
        }

        if (node.Summary == node.TypeName)
        {
            return true;
        }

        // The full name of a generic type includes assemblies in its arguments, so its text differs from the ToString() form. Check whether the head (before the arguments) is the same.
        var bracket = node.TypeName.IndexOf('[');
        return bracket > 0
            && node.TypeName.IndexOf('`') is var tick and > 0 && tick < bracket
            && node.Summary.Length > bracket
            && string.CompareOrdinal(node.Summary, 0, node.TypeName, 0, bracket + 1) == 0
            && node.Summary[^1] == ']';
    }

    /// <summary>The summary shown in list rows. The short type name if it is only a type name; otherwise the summary as is.</summary>
    public static string ShortSummary(VariableNode node) => IsTypeNameOnly(node) ? Short(node.Summary) : node.Summary;

    /// <summary>
    /// Shortens a type name: drops the namespace, and puts a generic type into the `List&lt;Int32&gt;` form. Reads the `ToString()` form and the form of the type name field (`[[...]]` with assemblies in the arguments).
    /// Example: `Dictionary`2[System.String,System.Int32]` → `Dictionary&lt;String,Int32&gt;`.
    /// </summary>
    public static string Short(string typeName)
    {
        var builder = new StringBuilder(typeName.Length);
        var position = 0;
        // A form that cannot be read (such as unclosed brackets) is returned as is, not cut at the point where reading stopped.
        return AppendType(typeName, ref position, builder) && position == typeName.Length ? builder.ToString() : typeName;
    }

    private static bool AppendType(string text, ref int position, StringBuilder builder)
    {
        var start = position;
        while (position < text.Length && text[position] is not ('[' or ']' or ','))
        {
            position++;
        }

        AppendName(text.AsSpan(start, position - start), builder);
        while (position < text.Length && text[position] == '[')
        {
            // Copy array marks (`[]`, `[,]`) as is.
            if (position + 1 < text.Length && text[position + 1] is ']' or ',')
            {
                var close = text.IndexOf(']', position);
                if (close < 0)
                {
                    return false;
                }

                builder.Append(text, position, close - position + 1);
                position = close + 1;
                continue;
            }

            if (position + 1 < text.Length && text[position + 1] == '[')
            {
                if (!AppendQualifiedArguments(text, ref position, builder))
                {
                    return false;
                }

                continue;
            }

            builder.Append('<');
            position++;
            while (true)
            {
                if (!AppendType(text, ref position, builder) || position >= text.Length)
                {
                    return false;
                }

                if (text[position] != ',')
                {
                    break;
                }

                builder.Append(',');
                position++;
            }

            if (text[position] != ']')
            {
                return false;
            }

            builder.Append('>');
            position++;
        }

        return true;
    }

    // Generic arguments in the form of the type name field (`[[type, assembly],[type, assembly]]`). Assembly names are dropped (they contain no brackets).
    private static bool AppendQualifiedArguments(string text, ref int position, StringBuilder builder)
    {
        builder.Append('<');
        position++;
        while (true)
        {
            if (position >= text.Length || text[position] != '[')
            {
                return false;
            }

            position++;
            if (!AppendType(text, ref position, builder))
            {
                return false;
            }

            if (position < text.Length && text[position] == ',')
            {
                position = text.IndexOf(']', position);
                if (position < 0)
                {
                    return false;
                }
            }

            if (position >= text.Length || text[position] != ']')
            {
                return false;
            }

            position++;
            if (position >= text.Length || text[position] != ',')
            {
                break;
            }

            builder.Append(',');
            position++;
        }

        if (position >= text.Length || text[position] != ']')
        {
            return false;
        }

        builder.Append('>');
        position++;
        return true;
    }

    // Drops the namespace (up to the last `.`) and the number of generic arguments (`` `2 ``). Keeps the `+` of nested types.
    private static void AppendName(ReadOnlySpan<char> name, StringBuilder builder)
    {
        var dot = name.LastIndexOf('.');
        var simple = dot >= 0 ? name[(dot + 1)..] : name;
        for (var i = 0; i < simple.Length; i++)
        {
            if (simple[i] == '`')
            {
                while (i + 1 < simple.Length && char.IsAsciiDigit(simple[i + 1]))
                {
                    i++;
                }

                continue;
            }

            builder.Append(simple[i]);
        }
    }
}
