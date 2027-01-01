using RealtimeDebugger.Hosts.App;
using RealtimeDebugger.Hosts.App.Services;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace RealtimeDebugger.Tests.Browser.Host;

/// <summary>
/// The rule that line breaks and escape sequences in strings a debuggee gave are not written as they are to the debugger's log (terminal and file).
/// Writes 1 entry in the same output form as the product (<c>{Message:lj}</c>), and checks that no lines are added and no ESC remains.
/// No browser is used (this is the layer that can reference the parts of the host).
/// </summary>
[Trait("Category", "Integration")]
public sealed class LogControlCharacterEscaperTests
{
    // The product's own template, so that a change of the product's output form is what these tests write with.
    private const string OutputTemplate = DebuggerApp.LogEventTemplate;

    /// <summary>A line break cannot make a fake line. Terminal escape sequences (ESC, the C1 CSI) become visible characters.</summary>
    [Theory]
    [Trait("Threat", "log-injection")]
    [InlineData("App\n12:00:00.000 [INF] Fake line", @"App\n12:00:00.000 [INF] Fake line")]
    [InlineData("App\r\nFake", @"App\r\nFake")]
    [InlineData("App\u001B[2J\u001B]0;title\u0007", @"App\u001B[2J\u001B]0;title\u0007")]
    [InlineData("App\u009B31m", @"App\u009B31m")]
    [InlineData("App\u2028Fake\u2029", @"App\u2028Fake\u2029")]
    [InlineData("a\tb\0c\u007F", @"a\tb\u0000c\u007F")]
    public void Log_ShouldWriteControlCharactersAsVisibleText(string processName, string expected)
    {
        var output = Write(logger => logger.Information("Process registered: {ProcessName} (pid {ProcessId})", processName, 42));

        Assert.Equal($" [INF]  Process registered: {expected} (pid 42){Environment.NewLine}", output);
    }

    /// <summary>
    /// Exception text can carry a string a debuggee gave (the path that could not be opened). Terminal escape sequences and a carriage return alone
    /// (which moves back to the start of the line and overwrites it) become visible characters there too.
    /// </summary>
    [Theory]
    [Trait("Threat", "log-injection")]
    [InlineData("open \u001B[2J\u001B]0;title\u0007 failed", @"open \u001B[2J\u001B]0;title\u0007 failed")]
    [InlineData("App\u009B31m", @"App\u009B31m")]
    [InlineData("real\rfake", @"real\rfake")]
    [InlineData("a\u2028b\u2029c\0d\b", @"a\u2028b\u2029c\u0000d\u0008")]
    public void Log_ShouldWriteControlCharactersInExceptionTextAsVisibleText(string exceptionMessage, string expected)
    {
        var output = Write(logger => logger.Error(new InvalidOperationException(exceptionMessage), "Failed for {ProcessName}", "App"));

        Assert.Equal(
            $" [ERR]  Failed for App{Environment.NewLine}System.InvalidOperationException: {expected}{Environment.NewLine}",
            output);
    }

    /// <summary>Line breaks and tabs in exception text stay as they are: a stack trace is written on several lines (positive control).</summary>
    [Fact]
    public void Log_ShouldKeepLineBreaksAndTabsInExceptionText()
    {
        var exception = Thrown(new InvalidOperationException("first\r\nsecond\n\tthird", new ArgumentException("inner")));

        var output = Write(logger => logger.Error(exception, "Failed"));

        Assert.Contains("   at ", exception.ToString(), StringComparison.Ordinal);
        Assert.Equal($" [ERR]  Failed{Environment.NewLine}{exception}{Environment.NewLine}", output);
    }

    /// <summary>Strings inside containers (arrays, structures, dictionaries) are escaped as JSON by the output form (the replacement is not applied on top). No lines are added, and no ESC remains.</summary>
    [Fact]
    [Trait("Threat", "log-injection")]
    public void Log_ShouldNotWriteRawControlCharacters_ForStringsInsideCollectionsAndStructures()
    {
        var output = Write(logger => logger.Information(
            "{Names} {@Project} {Labels}",
            new[] { "a\nb" },
            new { Name = "c\u001Bd" },
            new Dictionary<string, string> { ["k\re"] = "f\ng" }));

        Assert.DoesNotContain('\u001B', output);
        Assert.Equal(1, output.Split('\n').Length - 1);
        Assert.DoesNotContain('\r', output.TrimEnd('\r', '\n'));
        Assert.Contains(@"""a\nb""", output, StringComparison.Ordinal);
        Assert.Contains(@"""f\ng""", output, StringComparison.Ordinal);
    }

    /// <summary>Values without control characters are not changed (Windows path separators, Japanese, numbers; positive control).</summary>
    [Fact]
    public void Log_ShouldLeaveOrdinaryValuesUntouched()
    {
        var output = Write(logger => logger.Information("Map {Path} for {Name} took {Elapsed} ms", @"C:\work\obj\map.json", "観測アプリ", 12.5));

        Assert.Equal($@" [INF]  Map C:\work\obj\map.json for 観測アプリ took 12.5 ms{Environment.NewLine}", output);
        Assert.Same("plain", LogControlCharacterEscaper.Escape("plain"));
    }

    /// <summary>Gives the exception a stack trace.</summary>
    private static Exception Thrown(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }

    private static string Write(Action<Serilog.ILogger> write)
    {
        var sink = new TextSink();
        using (var logger = new LoggerConfiguration().Enrich.With(new LogControlCharacterEscaper()).WriteTo.Sink(sink).CreateLogger())
        {
            write(logger);
        }

        return sink.Output.ToString();
    }

    /// <summary>Turns events into text with the same formatting (output template) as the product's Console / File sinks.</summary>
    private sealed class TextSink : ILogEventSink
    {
        private readonly MessageTemplateTextFormatter _formatter = new(OutputTemplate, System.Globalization.CultureInfo.InvariantCulture);

        public StringWriter Output { get; } = new();

        public void Emit(LogEvent logEvent) => _formatter.Format(logEvent, Output);
    }
}
