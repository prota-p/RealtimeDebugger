using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;
using System.Text.Json;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Tests.Integration.Support;

namespace RealtimeDebugger.Tests.Integration.Session;

/// <summary>
/// E2E of the per-run folder structure of `.rtd/session/`: when a debuggee of the same project is restarted,
/// 2 run folders exist side by side, and the records of both (execution-activity / run-info) and the run list index remain intact.
/// </summary>
[Collection(DebuggeeIntegrationCollections.C)]
[Trait("Category", "Integration")]
public sealed class RunSessionStructureTests : IDisposable
{
    private readonly string _configurationRoot =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-run-structure-" + Guid.NewGuid().ToString("N"))).FullName;

    private string SessionDirectory => Path.Combine(_configurationRoot, ".rtd", "session");

    [Fact]
    public async Task DebuggeeRestart_ShouldCreateSeparateRunFolders_KeepingBothRecordsIntact()
    {
        var ct = TestContext.Current.CancellationToken;

        // Prepare `.rtd/config/`, which the configuration file source watches, first (empty = the normal case without configuration).
        Directory.CreateDirectory(Path.Combine(_configurationRoot, ".rtd", "config"));

        await using var debugger = new DebuggerTestFixture(configurationRootPath: _configurationRoot);
        await debugger.StartAsync(ct);

        // --- First run ---
        string firstRunDirectory;
        Guid firstRunId;
        await using (var firstHandle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync())
        {
            var firstProcess = await DebuggerAssertions.AssertProcessReceivedAsync(debugger.Client, firstHandle.ProcessId);
            firstRunId = firstProcess.RunId;
            firstRunDirectory = SessionFileLayout.BuildRunDirectoryName(firstProcess.RunStartedAt, firstProcess.RunId);

            await TestWait.UntilAsync(
                () => FindActivityFile(firstRunDirectory) != null,
                "first run's execution-activity.jsonl written",
                ct);

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(firstHandle);
        }

        // --- Second run (restart of the debuggee of the same project = another run) ---
        await using var secondHandle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var secondProcess = await DebuggerAssertions.AssertProcessReceivedAsync(debugger.Client, secondHandle.ProcessId);
        Assert.NotEqual(firstRunId, secondProcess.RunId);
        var secondRunDirectory = SessionFileLayout.BuildRunDirectoryName(secondProcess.RunStartedAt, secondProcess.RunId);
        Assert.NotEqual(firstRunDirectory, secondRunDirectory);

        await TestWait.UntilAsync(
            () => FindActivityFile(secondRunDirectory) != null,
            "second run's execution-activity.jsonl written",
            ct);

        // --- The records of both are intact ---
        // First run: the folder and the records remain, and meta is still attributed to its own run (not overwritten by the second run).
        var firstActivityFile = FindActivityFile(firstRunDirectory);
        Assert.NotNull(firstActivityFile);
        AssertActivityFileBelongsToRun(firstActivityFile!, firstRunId);
        AssertActivityFileBelongsToRun(FindActivityFile(secondRunDirectory)!, secondProcess.RunId);

        Assert.True(File.Exists(Path.Combine(SessionDirectory, "runs", firstRunDirectory, "run-info.json")));
        Assert.True(File.Exists(Path.Combine(SessionDirectory, "runs", secondRunDirectory, "run-info.json")));

        // session-info.json (the run list index) lists both, without removing the ended first run.
        using var sessionInfo = JsonDocument.Parse(LiveSessionFile.ReadAllText(Path.Combine(SessionDirectory, "session-info.json")));
        var indexedRunIds = sessionInfo.RootElement.GetProperty("runs").EnumerateArray()
            .Select(run => run.GetProperty("runId").GetGuid())
            .ToList();
        Assert.Contains(firstRunId, indexedRunIds);
        Assert.Contains(secondProcess.RunId, indexedRunIds);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(secondHandle);
    }

    /// <summary>Searches for execution-activity.jsonl under the run folder (in any project subfolder).</summary>
    private string? FindActivityFile(string runDirectoryName)
    {
        var runDirectory = Path.Combine(SessionDirectory, "runs", runDirectoryName);
        if (!Directory.Exists(runDirectory))
        {
            return null;
        }

        return Directory
            .EnumerateFiles(runDirectory, "execution-activity.jsonl", SearchOption.AllDirectories)
            .FirstOrDefault();
    }

    private static void AssertActivityFileBelongsToRun(string activityFilePath, Guid expectedRunId)
    {
        var metaLine = LiveSessionFile.ReadFirstLine(activityFilePath);
        using var meta = JsonDocument.Parse(metaLine);
        Assert.Equal("meta", meta.RootElement.GetProperty("type").GetString());
        Assert.Equal(expectedRunId, meta.RootElement.GetProperty("runId").GetGuid());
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
