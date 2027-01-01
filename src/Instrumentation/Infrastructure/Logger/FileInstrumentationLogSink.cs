using System;
using System.IO;
using System.Text;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Logger;

/// <summary>Destination that appends to one file. If it cannot be opened or written, nothing is written from then on (never stops the user's app).</summary>
internal sealed class FileInstrumentationLogSink : IInstrumentationLogSink
{
    private readonly TimeProvider _timeProvider;

    // Protects: writes to _writer, and its swap when it can no longer be written. Because the threads of the parts write concurrently.
    private readonly object _gate = new object();
    private StreamWriter? _writer;

    private FileInstrumentationLogSink(StreamWriter writer, TimeProvider timeProvider)
    {
        _writer = writer;
        _timeProvider = timeProvider;
    }

    /// <summary>Opens the file. null if it cannot be opened (no log is output).</summary>
    public static FileInstrumentationLogSink? TryOpen(string path, TimeProvider timeProvider)
    {
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            return new FileInstrumentationLogSink(new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true }, timeProvider);
        }
#pragma warning disable RTD1801 // If the log destination cannot be opened, no log is output (carries no observed facts)
        catch
#pragma warning restore RTD1801
        {
            return null;
        }
    }

    public void Write(InstrumentationLogLevel level, string category, string message, Exception? exception)
    {
        var line = InstrumentationLogLine.Format(_timeProvider.GetLocalNow(), level, category, message, exception);
        lock (_gate)
        {
            if (_writer == null)
            {
                return;
            }

            try
            {
                _writer.WriteLine(line);
            }
#pragma warning disable RTD1801 // Once the log can no longer be written, nothing is written from then on (carries no observed facts)
            catch
#pragma warning restore RTD1801
            {
                _writer = null;
            }
        }
    }
}
