using System.Globalization;
using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Tests.Fixtures;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Logger;

/// <summary>
/// The instrumentation log (for RTD developers): written only when an environment variable points at a destination, and otherwise not even the message is built. A destination that cannot be written is given up without stopping the app.
/// </summary>
public sealed class InstrumentationLogTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 17, 8, 56, 283, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(Now, TimeZoneInfo.Utc);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "rtd-instrumentation-log-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void FromEnvironment_WithoutValue_ShouldHaveNoSink(string? value)
    {
        Assert.Null(InstrumentationLogSinkFactory.FromEnvironment(_time, _ => value));
    }

    [Theory]
    [InlineData("console")]
    [InlineData("Console")]
    public void FromEnvironment_WithConsole_ShouldWriteToStandardOutput(string value)
    {
        Assert.IsType<ConsoleInstrumentationLogSink>(InstrumentationLogSinkFactory.FromEnvironment(_time, _ => value));
    }

    [Fact]
    public void FromEnvironment_WithPath_ShouldAppendLinesToTheFile()
    {
        var path = Path.Combine(_directory, "nested", "instrumentation.log");
        var sink = InstrumentationLogSinkFactory.FromEnvironment(_time, name => name == InstrumentationLogSinkFactory.EnvironmentVariable ? path : null);
        var log = new InstrumentationLog("Rtd.Component", sink);

        log.Information("started");
        log.Warning(new InvalidOperationException("boom"), "failed");

        var lines = ReadShared(path);
        Assert.Equal("2026-12-10 17:08:56.283 [INF] Rtd.Component started", lines[0]);
        Assert.Equal("2026-12-10 17:08:56.283 [WRN] Rtd.Component failed", lines[1]);
        Assert.Equal("System.InvalidOperationException: boom", lines[2]);
    }

    [Fact]
    public void FromEnvironment_WithUnopenablePath_ShouldHaveNoSink()
    {
        // The name of an existing folder cannot be opened as a file
        Directory.CreateDirectory(_directory);

        Assert.Null(InstrumentationLogSinkFactory.FromEnvironment(_time, _ => _directory));
    }

    [Fact]
    public void DisabledLog_ShouldNotEvaluateTheMessage()
    {
        var evaluated = 0;

        InstrumentationLog.Disabled.Debug($"count={++evaluated}");
        InstrumentationLog.Disabled.Error(new InvalidOperationException(), $"count={++evaluated}");

        Assert.Equal(0, evaluated);
    }

    [Fact]
    public void EnabledLog_ShouldFormatValuesInvariantly()
    {
        var sink = new RecordingSink();
        var log = new InstrumentationLog("Rtd.Component", sink);
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            log.Debug($"value={1.5} name={"x"}");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        Assert.Equal((InstrumentationLogLevel.Debug, "Rtd.Component", "value=1.5 name=x"), sink.Entries.Single());
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            // The destination file is not closed (it stays open until the process ends), so failing to delete it is not a failure
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static string[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }

    private sealed class RecordingSink : IInstrumentationLogSink
    {
        public List<(InstrumentationLogLevel Level, string Category, string Message)> Entries { get; } = [];

        public void Write(InstrumentationLogLevel level, string category, string message, Exception? exception)
            => Entries.Add((level, category, message));
    }
}
