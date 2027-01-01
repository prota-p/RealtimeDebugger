using System.Globalization;
using System.Text;
using Serilog.Core;
using Serilog.Events;

namespace RealtimeDebugger.Hosts.App.Services;

/// <summary>Replaces control characters in the string values written to the log with a visible form (<c>\n</c>, <c>\u001B</c>).</summary>
/// <remarks>
/// Log values include strings stated by the debuggee (process name, paths etc.). The output format writes values as is, so a newline becomes a fake line, and
/// an escape sequence becomes a command to the terminal that started the debugger. Instead of removing them at every boundary that receives values, they are replaced at one place, the exit
/// (log statements added in the future are not missed either). Log messages (templates) are not touched.
/// An enricher cannot replace the exception of an event, so its replaced text is added as a property that the output templates write in place of <c>{Exception}</c>.
/// </remarks>
internal sealed class LogControlCharacterEscaper : ILogEventEnricher
{
    internal const string ExceptionTextProperty = "ExceptionText";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        EscapeStringValues(logEvent);
        if (logEvent.Exception is { } exception)
        {
            logEvent.AddOrUpdateProperty(new LogEventProperty(
                ExceptionTextProperty,
                new ScalarValue(EscapeExceptionText(exception.ToString()) + Environment.NewLine)));
        }
    }

    private static void EscapeStringValues(LogEvent logEvent)
    {
        // Only values that are themselves strings are replaced. Those are the only ones the output format (`{Message:lj}`) writes as is,
        // and Serilog writes strings in containers (arrays, structures, dictionaries) escaped in JSON form.
        List<LogEventProperty>? replaced = null;
        foreach (var property in logEvent.Properties)
        {
            if (property.Value is ScalarValue { Value: string text } && !ReferenceEquals(Escape(text), text))
            {
                (replaced ??= []).Add(new LogEventProperty(property.Key, new ScalarValue(Escape(text))));
            }
        }

        if (replaced == null)
        {
            return;
        }

        foreach (var property in replaced)
        {
            logEvent.AddOrUpdateProperty(property);
        }
    }

    /// <summary>Replaces control characters (U+0000 to 001F, 007F to 009F) and line separators (U+2028, 2029) with visible characters.</summary>
    internal static string Escape(string text) => Escape(text, keepLineStructure: false);

    /// <summary>For exception text: line breaks and tabs stay (the stack trace). A CR alone is replaced, because a terminal overwrites the line after it.</summary>
    internal static string EscapeExceptionText(string text) => Escape(text, keepLineStructure: true);

    private static string Escape(string text, bool keepLineStructure)
    {
        var first = IndexOfUnsafe(text, keepLineStructure);
        if (first < 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length + 16);
        builder.Append(text, 0, first);
        for (var i = first; i < text.Length; i++)
        {
            var c = text[i];
            if (!IsUnsafe(text, i, keepLineStructure))
            {
                builder.Append(c);
                continue;
            }

            switch (c)
            {
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    builder.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    break;
            }
        }

        return builder.ToString();
    }

    private static int IndexOfUnsafe(string text, bool keepLineStructure)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (IsUnsafe(text, i, keepLineStructure))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsUnsafe(string text, int index, bool keepLineStructure)
    {
        var c = text[index];
        if (keepLineStructure && (c is '\n' or '\t' || (c == '\r' && index + 1 < text.Length && text[index + 1] == '\n')))
        {
            return false;
        }

        return char.IsControl(c) || c == (char)0x2028 || c == (char)0x2029;
    }
}
