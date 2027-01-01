using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Logger;

/// <summary>Handler that builds a log message from an interpolated string. If the log is disabled (normally), neither the string nor the value conversions are created.</summary>
[InterpolatedStringHandler]
internal readonly ref struct InstrumentationLogMessage
{
    private readonly StringBuilder? _builder;

    public InstrumentationLogMessage(int literalLength, int formattedCount, InstrumentationLog log, out bool isEnabled)
    {
        isEnabled = log.IsEnabled;
        _builder = isEnabled ? new StringBuilder(literalLength + formattedCount * 16) : null;
    }

    public void AppendLiteral(string value) => _builder?.Append(value);

    public void AppendFormatted<T>(T value) => AppendFormatted(value, format: null);

    public void AppendFormatted<T>(T value, string? format)
        => _builder?.Append(value is IFormattable formattable ? formattable.ToString(format, CultureInfo.InvariantCulture) : value?.ToString());

    public override string ToString() => _builder?.ToString() ?? string.Empty;
}
