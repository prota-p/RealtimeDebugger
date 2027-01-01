using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Infrastructure.Screenshots;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.Screenshots;

/// <summary>The capture worker with its surroundings (a fake port, a manual clock, one run, a temporary output folder). Each test creates its own instance; disposing it deletes the folder.</summary>
internal sealed class ScreenshotCaptureWorkerHarness : IDisposable
{
    public const int ProcessId = 4321;
    public const string ProjectKey = ObservedProcessBuilder.DefaultProjectStableKey;
    public const string OtherProjectKey = "tests/debuggees/OtherProject";

    private readonly DateTimeOffset _startTime = new(2026, 9, 11, 10, 0, 0, TimeSpan.Zero);

    public string RootPath { get; } = Path.Combine(Path.GetTempPath(), "rtd-screenshot-tests", Guid.NewGuid().ToString("N"));

    public Guid RunId { get; } = Guid.NewGuid();

    public ProcessRepository Processes { get; } = new();

    public FakeScreenshotCapturer Capturer { get; } = new();

    public ManualTimeProvider TimeProvider { get; } = new(new DateTimeOffset(2026, 9, 11, 10, 0, 1, TimeSpan.Zero));

    public string ScreenshotsDirectory => Path.Combine(
        SessionFileLayout.BuildSessionDirectory(Path.Combine(RootPath, ".rtd")),
        SessionFileLayout.BuildRunScreenshotsRelativePath(SessionFileLayout.BuildRunDirectoryName(_startTime, RunId)));

    public void Dispose()
    {
        if (Directory.Exists(RootPath))
        {
            Directory.Delete(RootPath, recursive: true);
        }
    }

    public ScreenshotCaptureWorker CreateWorker(
        ObservationConfigurationRegistry? registry = null,
        long storageLimitBytes = 1024 * 1024,
        int ringTicks = 3000,
        IScreenshotStore? store = null,
        CapturingGapReporter? gapReporter = null,
        ILogger<ScreenshotCaptureWorker>? logger = null)
    {
        var options = new DebuggerHostOptions
        {
            RtdRootPath = RootPath,
            ScreenshotStorageLimitBytesPerRun = storageLimitBytes,
            FlightRecorderRingTicks = ringTicks,
        };

        var worker = new ScreenshotCaptureWorker(
            logger ?? NullLogger<ScreenshotCaptureWorker>.Instance,
            options,
            Processes,
            registry ?? ScreenshotTestData.ProcessIntent(),
            store ?? new FileScreenshotStore(),
            TimeProvider,
            Capturer,
            gapReporter);

        Assert.True(worker.TryBegin());
        return worker;
    }

    /// <summary>Replaces the intent (in the product, `ObservationConfigurationService` replaces the ledger, and it reaches the worker through the same event).</summary>
    public static void Replace(ScreenshotCaptureWorker worker, ObservationConfigurationRegistry registry, AcceptedObservationConfiguration configuration)
        => worker.OnObservationConfigurationChanged(registry.Replace(configuration));

    public ObservedProcess RegisterRun(params string[] extraProjectKeys)
        => RegisterRun(ProcessId, extraProjectKeys);

    public ObservedProcess RegisterRun(int? processId, params string[] extraProjectKeys)
    {
        var builder = new ObservedProcessBuilder()
            .WithProcessId(processId)
            .WithRunId(RunId)
            .WithStartTime(_startTime)
            .WithProject(Guid.NewGuid(), statementCount: 1);

        foreach (var projectKey in extraProjectKeys)
        {
            builder = builder.WithProject(Guid.NewGuid(), statementCount: 1, projectKey);
        }

        var process = builder.Build();
        Processes.Register(process, process.WebSocketClientId);
        return process;
    }

    public ScreenshotCoverage CoverageOf(ScreenshotCaptureWorker worker, string projectStableKey = ProjectKey)
        => worker.Coverage[new ScreenshotCoverageKey(RunId, projectStableKey)];

    /// <summary>Plays the role of the observation thread (the receiving side only assigns run → latest tick).</summary>
    public void AdvanceTickTo(ScreenshotCaptureWorker worker, ulong tickSeq)
    {
        TimeProvider.Advance(TimeSpan.FromMilliseconds(100));
        worker.RecordLatestTick(RunId, tickSeq);
    }

    public IReadOnlyList<string> ReadLines()
    {
        var path = Path.Combine(ScreenshotsDirectory, SessionFileLayout.ScreenshotIndexFileName);
        return File.Exists(path) ? File.ReadAllLines(path) : [];
    }

    public static bool IsFrame(string line) => line.Contains("\"type\":\"frame\"", StringComparison.Ordinal);

    public static bool IsCoverage(string line) => line.Contains("\"type\":\"coverage\"", StringComparison.Ordinal);
}
