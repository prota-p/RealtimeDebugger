using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using System.Collections.Concurrent;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Integration.Support;

namespace RealtimeDebugger.Tests.Integration.ObservationConfiguration;

/// <summary>Verifies with a real debuggee: configure → write out → restart `DebuggerHost` → the same configuration is read back and applied automatically to a new run.</summary>
[Collection(DebuggeeIntegrationCollections.D)]
[Trait("Category", "Integration")]
public sealed class ObservationConfigurationPersistenceE2ETests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-configuration-persistence-e2e-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A failure to clean up the temporary directory does not affect the test result.
        }
    }

    [Fact]
    public async Task ObservationConfiguration_ShouldSurviveHostRestart_AndApplyToNewRun()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(_root, ".rtd"));
        var setsDirectory = Path.Combine(_root, ".rtd", "config", "observation", "sets");
        var configurationPath = Path.Combine(setsDirectory, "default.json");

        // Step 1: configure and stop. The debounce is made long, to pin down that the write happens in the flush at stop.
        string projectStableKey;
        int startCount;
        await using (var first = new DebuggerHost(CreateOptions()))
        {
            await first.StartAsync(ct);
            await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
            var process = await DebuggerAssertions.AssertProcessReceivedAsync(first, debuggee.ProcessId);
            var project = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(process, "WorkloadApp", ct);
            projectStableKey = project.ProjectStableKey;
            // Rows placed on all statements are 1 per Statement Start (DebuggeeScenario.EnableAllTracepointsAsync)
            startCount = Enumerable.Range(0, project.InstrumentationMap!.StatementMappings.Count).Count(statementId => project.StatementStarts.KeyOf(statementId) == statementId);

            await DebuggeeScenario.EnableAllTracepointsAsync(first, project, ct);
            var acceptance = await first.UpdateObservationSetRowAsync(ObservationSet.DefaultId, projectStableKey, 0, row => row! with { Wait = TimeSpan.FromMilliseconds(250) }, ct);
            Assert.True(acceptance.IsAccepted);
            Assert.False(File.Exists(configurationPath), "The file must not be written before the debounce elapses.");

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }

        Assert.True(File.Exists(configurationPath), "StopAsync must flush the pending change.");
        var written = await File.ReadAllTextAsync(configurationPath, ct);
        Assert.Contains("\"version\": 2", written);
        // The rows in the file have the anchors added from the connected build when they were placed.
        Assert.Contains("\"anchor\"", written);

        // Step 2: on restart the same configuration is read back, and applied automatically to the new run at registration (a TraceHit arrives).
        await using var second = new DebuggerHost(CreateOptions());
        var bindingReports = new ConcurrentQueue<ObservationConfigurationBindingReport>();
        second.ObservationConfigurationBindingReported += bindingReports.Enqueue;
        await second.StartAsync(ct);

        var view = second.GetObservationConfiguration();
        Assert.Equal(1, view.Snapshot.Revision);
        Assert.Equal(setsDirectory, view.Persistence.DirectoryPath);
        Assert.Null(view.Persistence.LastFailure);
        var restored = view.Snapshot.Accepted.Sets[ObservationSet.DefaultId];
        Assert.Equal(startCount, restored.Rows.Count);
        Assert.All(restored.Rows, row => Assert.Equal((projectStableKey, true), (row.ProjectStableKey, row.IsTracing)));
        Assert.All(restored.Rows, row => Assert.NotNull(row.Anchor));
        Assert.Equal((0, TimeSpan.FromMilliseconds(250)), restored.Rows.Where(row => row.Wait != null).Select(row => (row.StatementId, row.Wait!.Value)).Single());

        var callback = new RecordingObservationTickCallback();
        second.ObservationTickReceived += callback.OnObservationTick;
        await using var secondDebuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var secondProcess = await DebuggerAssertions.AssertProcessReceivedAsync(second, secondDebuggee.ProcessId);
        var secondProject = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(secondProcess, "WorkloadApp", ct);

        await TestWait.UntilAsync(
            () => bindingReports.Any(report =>
                report.ProjectStableKey == projectStableKey
                && report.BuildId == secondProject.BuildId
                && report.Revision == 1
                && report.ObservationConfigurationKind == ObservationConfigurationKind.Tracepoint),
            "restored configuration applied to the new run on registration",
            ct);

        await TestWait.UntilAsync(
            async () =>
            {
                if (callback.TraceHits.Any(hit => hit.BuildId == secondProject.BuildId))
                {
                    return true;
                }

                await secondDebuggee.SendLineAsync(TestConstants.DebugeeCommands.Trace);
                return callback.TraceHits.Any(hit => hit.BuildId == secondProject.BuildId);
            },
            "TraceHit from the restored Tracepoints received",
            ct);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(secondDebuggee);
    }

    private DebuggerHostOptions CreateOptions()
        => new()
        {
            Port = TestPorts.DebuggerServer,
            RtdRootPath = _root,
            ObservationConfigurationWriteDebounce = TimeSpan.FromMinutes(1),
        };
}
