using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;
using System.Collections.Concurrent;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Harness;

/// <summary>Gathers the destinations of the diagnostic output of integration tests (the debugger log, the stdout / stderr of debuggees).</summary>
/// <remarks>
/// By default, does not echo to the console but accumulates in a buffer, and writes it to the test output **only when the test fails** (written by <c>IntegrationDiagnosticsAttribute</c> in Support of tests/Integration).
/// To stream what is happening during a run, set the environment variable <see cref="EchoEnvironmentVariableName"/>.
/// The buffer is emptied at the start of a test, so the logs of fixture cleanup do not bury the diagnostics of a failure.
/// For how the buffers are divided and passed, see tests/Harness/README.md「Practices」.
/// </remarks>
internal static class IntegrationDiagnostics
{
    public const string EchoEnvironmentVariableName = "REALTIMEDEBUGGER_TEST_ECHO";

    // The destination for contexts without a collection (if any). It is not dumped, but echo works.
    private const string DefaultBufferName = "(no collection)";

    private static readonly ConcurrentDictionary<string, DiagnosticsBuffer> Buffers = new(StringComparer.Ordinal);

    public static bool EchoToConsole { get; } =
        Environment.GetEnvironmentVariable(EchoEnvironmentVariableName) is "1" or "true" or "True";

    /// <summary>The buffer of the collection of the running test. Call in the context of the test (the test thread and its async continuations).</summary>
    public static DiagnosticsBuffer Current => BufferOf(DebuggeeIntegrationCollections.CurrentName() ?? DefaultBufferName);

    /// <summary>The buffer of the named collection. Code that creates things outside the context of a test (a collection fixture) looks it up by the name of its own collection.</summary>
    public static DiagnosticsBuffer BufferOf(string name) => Buffers.GetOrAdd(name, static _ => new DiagnosticsBuffer());

    public static void BeginTest() => Current.Clear();

    /// <summary>Writes to all existing buffers. For facts about the whole process (the stalls of <see cref="ProcessStallWatch"/>), which then appear in the raw text no matter which collection's test fails.</summary>
    public static void WriteToAll(string source, string text)
    {
        foreach (var buffer in Buffers.Values)
        {
            buffer.Write(source, text);
        }
    }
}

/// <summary>The diagnostics buffer of one collection.</summary>
internal sealed class DiagnosticsBuffer
{
    /// <summary>The retention limit for one test. An endless accumulation cannot be read anyway, so only the count is reported for the excess.</summary>
    public const int MaxBufferedLines = 5_000;

    // Protects: the buffer lines and the overflow count (written from the reader threads of debuggees, the internal threads of the debugger, and the test thread).
    private readonly Lock _gate = new();
    private readonly List<string> _lines = [];
    private int _droppedLineCount;

    public void Write(string source, string text)
    {
        var line = $"[{source}] {text}";

        if (IntegrationDiagnostics.EchoToConsole)
        {
            Console.Out.WriteLine(line);
        }

        lock (_gate)
        {
            if (_lines.Count >= MaxBufferedLines)
            {
                _droppedLineCount++;
                return;
            }

            _lines.Add(line);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _lines.Clear();
            _droppedLineCount = 0;
        }
    }

    public (string[] Lines, int Dropped) Snapshot()
    {
        lock (_gate)
        {
            return ([.. _lines], _droppedLineCount);
        }
    }
}

/// <summary>The sink that sends the Serilog log of the debugger to the diagnostics buffer. The creating side (in the context of the test) passes the buffer.</summary>
internal sealed class IntegrationDiagnosticsSink(DiagnosticsBuffer buffer) : ILogEventSink
{
    private const string OutputTemplate = "{Timestamp:HH:mm:ss.fff} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}";

    private readonly MessageTemplateTextFormatter _formatter = new(OutputTemplate, formatProvider: null);

    public void Emit(LogEvent logEvent)
    {
        using var writer = new StringWriter();
        _formatter.Format(logEvent, writer);
        buffer.Write("Debugger", writer.ToString().TrimEnd());
    }
}
