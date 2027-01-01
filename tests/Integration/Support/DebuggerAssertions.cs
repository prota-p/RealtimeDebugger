using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Integration.Support;

internal static class DebuggerAssertions
{
    public static async Task<ObservedProcess> AssertProcessReceivedAsync(
        DebuggerHost client,
        int expectedProcessId,
        string? assertionContext = null)
    {
        var context = assertionContext ?? $"Process {expectedProcessId}";

        await TestWait.UntilAsync(
            () => client.GetProcesses().Any(p => p.ProcessId == expectedProcessId),
            $"{context}: ProcessRegistration received");

        // What the test knows is the OS pid of the started debuggee (Run Summary metadata). The identifier in the public API is the run id, so look up the run from the pid before using the API.
        var observedProcess = client.GetProcesses().Single(p => p.ProcessId == expectedProcessId);
        Assert.Same(observedProcess, client.GetProcess(observedProcess.RunId));
        Assert.NotEmpty(observedProcess.ProcessName);
        Assert.NotEmpty(observedProcess.MachineName);

        return observedProcess;
    }

    public static async Task<ObservedProject> AssertProjectReceivedAsync(
        ObservedProcess observedProcess,
        string? assertionContext = null)
    {
        var context = assertionContext ?? $"Process {observedProcess.ProcessId}";

        await TestWait.UntilAsync(
            () => observedProcess.Projects.Count,
            count => count > 0,
            $"{context}: ProjectRegistration received");

        Assert.True(observedProcess.Projects.Count > 0,
            $"{context}: Expected at least one project to be registered");

        var observedProject = observedProcess.Projects.Values.First();
        Assert.NotEmpty(observedProject.ProjectName);
        Assert.NotEqual(Guid.Empty, observedProject.BuildId);
        Assert.NotEmpty(observedProject.ProjectRootPath);
        Assert.NotEmpty(observedProject.InstrumentationMap.FileMappings);

        return observedProject;
    }

    /// <summary>Waits until the project with the given name is registered with its InstrumentationMap, and returns that project.</summary>
    public static async Task<ObservedProject> AssertProjectWithInstrumentationMapReceivedAsync(
        ObservedProcess observedProcess,
        string projectName,
        CancellationToken ct = default)
    {
        await TestWait.UntilAsync(
            () => observedProcess.Projects.Values.Any(project =>
                project.ProjectName == projectName),
            $"{projectName} project registered with its instrumentation map",
            ct);

        return observedProcess.Projects.Values.Single(project => project.ProjectName == projectName);
    }

    /// <summary>
    /// Waits until all registered builds of the run finish applying a configuration of <paramref name="revision"/> or later (reads the Applied Reports).
    /// A statement execution that starts after this returns is observed with that configuration. A test that sends input only once right after placing a configuration puts this in between.
    /// </summary>
    /// <param name="revision">The reply of the configuration operation (<c>ObservationConfigurationAcceptance.Revision</c>).</param>
    public static Task WaitForObservationConfigurationAppliedAsync(
        DebuggerHost client,
        ObservedProcess observedProcess,
        long revision,
        CancellationToken ct = default)
        => TestWait.UntilAsync(
            () =>
            {
                var applied = client.GetObservationConfiguration().AppliedReports
                    .Where(report => report.RunId == observedProcess.RunId)
                    .ToDictionary(report => report.BuildId, report => report.Revision);
                return string.Join(
                    ", ",
                    observedProcess.Projects.Values
                        .Where(project => !applied.TryGetValue(project.BuildId, out var appliedRevision) || appliedRevision < revision)
                        .Select(project => $"{project.ProjectName}={(applied.TryGetValue(project.BuildId, out var appliedRevision) ? appliedRevision : -1)}"));
            },
            pending => pending.Length == 0,
            $"every build of run {observedProcess.RunId} applied configuration revision {revision} (last observed = builds still behind)",
            ct);

    /// <summary>Checks that the one Recording the tab's store has open is <paramref name="recordingId"/>, and returns it.</summary>
    public static OpenedRecordingState AssertOpenedRecording(IObservationState store, string recordingId)
    {
        var opened = store.OpenedRecording;
        Assert.NotNull(opened);
        Assert.Equal(recordingId, opened.RecordingId);
        return opened;
    }
}
