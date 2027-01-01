using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using System.Text.Json;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Tests.Integration.Support;

namespace RealtimeDebugger.Tests.Integration.Recording;

/// <summary>
/// E2E of a Freeze that bundles all runs: when 2 debuggees of the same project are frozen while both are alive,
/// both runs are in the Recording under the `runs/<run>/` hierarchy, and run-info / execution-timeline can be read standalone.
/// </summary>
[Collection(DebuggeeIntegrationCollections.B)]
[Trait("Category", "Integration")]
public sealed class RunRecordingStructureTests : IDisposable
{
    private readonly string _configurationRoot =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-run-recording-" + Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public async Task FreezeWithTwoLiveRuns_ShouldIncludeBothRuns_ReadableStandalone()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(_configurationRoot, ".rtd", "config"));

        await using var debugger = new DebuggerTestFixture(configurationRootPath: _configurationRoot);
        await debugger.StartAsync(ct);

        await using var firstHandle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        await using var secondHandle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();

        var firstProcess = await DebuggerAssertions.AssertProcessReceivedAsync(debugger.Client, firstHandle.ProcessId);
        var secondProcess = await DebuggerAssertions.AssertProcessReceivedAsync(debugger.Client, secondHandle.ProcessId);
        Assert.NotEqual(firstProcess.RunId, secondProcess.RunId);

        // Wait for the Flight Recorder history of both runs (accumulated as ticks arrive), so that the Freeze is not empty.
        await TestWait.UntilAsync(
            () => new[] { firstProcess, secondProcess }.All(process =>
                process.Projects.Values.Any(project => !project.CaptureFlightRecorderHistory().IsEmpty)),
            "Flight Recorder history accumulated for both runs",
            ct);

        var recordingDirectory = (await debugger.Client.FreezeAsync(note: "two live runs", ct))?.RecordingDirectory;
        Assert.NotNull(recordingDirectory);

        // Both runs are bundled under the runs/<run>/ hierarchy, and run-info and timeline can be read standalone (including the runId attribution in meta).
        foreach (var process in new[] { firstProcess, secondProcess })
        {
            var runDirectory = Path.Combine(
                recordingDirectory!, "runs", SessionFileLayout.BuildRunDirectoryName(process.RunStartedAt, process.RunId));

            using var runInfo = JsonDocument.Parse(File.ReadAllText(Path.Combine(runDirectory, "run-info.json")));
            Assert.Equal(process.RunId, runInfo.RootElement.GetProperty("runId").GetGuid());
            Assert.Equal(process.ProcessId, runInfo.RootElement.GetProperty("processId").GetInt32());

            // 1 process can have multiple projects (e.g. WorkloadApp + referenced libraries). Confirm that every timeline is attributed to its own run.
            var timelinePaths = Directory
                .EnumerateFiles(runDirectory, "execution-timeline.jsonl", SearchOption.AllDirectories)
                .ToList();
            Assert.NotEmpty(timelinePaths);
            foreach (var timelinePath in timelinePaths)
            {
                using var timelineMeta = JsonDocument.Parse(File.ReadLines(timelinePath).First());
                Assert.Equal("meta", timelineMeta.RootElement.GetProperty("type").GetString());
                Assert.Equal(process.RunId, timelineMeta.RootElement.GetProperty("runId").GetGuid());
            }
        }

        // recording-info (the completion marker) lists both runs.
        using var recordingInfo = JsonDocument.Parse(File.ReadAllText(Path.Combine(recordingDirectory!, "recording-info.json")));
        var recordedRunIds = recordingInfo.RootElement.GetProperty("runs").EnumerateArray()
            .Select(run => run.GetProperty("runId").GetGuid())
            .ToList();
        Assert.Contains(firstProcess.RunId, recordedRunIds);
        Assert.Contains(secondProcess.RunId, recordedRunIds);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(firstHandle, secondHandle);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_configurationRoot, recursive: true);
        }
        catch
        {
            // A failure to clean up under temp must not affect the test result.
        }
    }
}
