using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Integration.Support;

/// <summary>Common scenarios of the integration tests that drive a real debuggee (command sending loop, from registration to TraceHit capture).</summary>
internal static class DebuggeeScenario
{
    /// <summary>
    /// Places rows in the `default` set that record all statements of the project, so that the statement that captures payload need not be identified (the anchors are added from the connected build).
    /// 1 row per Statement Start (2 rows on the same start are both Invalid; 1 row applies to all statements of the start).
    /// </summary>
    /// <returns>The revision number of the placed configuration. To wait until it takes effect, pass it to <see cref="DebuggerAssertions.WaitForObservationConfigurationAppliedAsync"/>.</returns>
    public static async Task<long> EnableAllTracepointsAsync(
        DebuggerHost client,
        ObservedProject observedProject,
        CancellationToken ct)
    {
        var rows = Enumerable.Range(0, observedProject.InstrumentationMap!.StatementMappings.Count)
            .Where(statementId => observedProject.StatementStarts.KeyOf(statementId) == statementId)
            .Select(statementId => Unanchored(observedProject.ProjectStableKey, statementId))
            .ToArray();
        var acceptance = await client.PutObservationSetAsync(Default(rows), ct);
        Assert.True(acceptance.IsAccepted, string.Join(", ", acceptance.ValidationErrors.Select(error => $"{error.Kind} at {error.Location}: {error.Detail}")));
        return acceptance.Revision;
    }

    /// <summary>
    /// Combines process registration, getting the InstrumentationMap, enabling Tracepoints on all statements, and getting the first TraceHit that contains the "payload" object variable.
    /// Waits by the Applied Report until the configuration takes effect, then sends <c>trace</c> only once, so on return the debuggee has run <c>trace</c> exactly once.
    /// </summary>
    public static async Task<(ObservedProcess ObservedProcess, ObservedProject ObservedProject, RecordedTraceHit PayloadTraceHit)>
        RegisterProcessAndCapturePayloadTraceHitAsync(
            DebuggerHost client,
            DebuggeeProcessHandle handle,
            RecordingObservationTickCallback callback,
            string projectName = "WorkloadApp")
    {
        client.ObservationTickReceived += callback.OnObservationTick;

        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(client, handle.ProcessId);
        var observedProject = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(
            observedProcess,
            projectName,
            TestContext.Current.CancellationToken);

        var revision = await EnableAllTracepointsAsync(client, observedProject, TestContext.Current.CancellationToken);
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(client, observedProcess, revision, TestContext.Current.CancellationToken);

        await handle.SendLineAsync(TestConstants.DebugeeCommands.Trace);

        RecordedTraceHit? payloadTraceHit = null;
        await TestWait.UntilAsync(
            () =>
            {
                payloadTraceHit = callback.TraceHits.FirstOrDefault(traceHit =>
                    traceHit.BuildId == observedProject.BuildId
                    && traceHit.Locals.Any(variable =>
                        variable.Name == "payload" && variable.Kind == VariableKind.Object));
                return payloadTraceHit != null;
            },
            "TraceHit containing object variable 'payload' received",
            TestContext.Current.CancellationToken);

        return (observedProcess, observedProject, payloadTraceHit!);
    }

    /// <summary>Looks up the statement that starts on a line from the file name and the text in the line (statement ids are not hard-coded, so this follows changes in the debuggee's source).</summary>
    public static (int FileIndex, int StatementId) FindStatement(RunProjectState project, string fileName, string lineText)
    {
        var files = project.InstrumentationMap.FileMappings;
        var fileIndex = Enumerable.Range(0, files.Count).Single(i => files[i].FileRelativePath.EndsWith(fileName, StringComparison.Ordinal));
        var lines = File.ReadAllLines(Path.Combine(project.ProjectRootPath, files[fileIndex].FileRelativePath));
        var lineNumber = Array.FindIndex(lines, line => line.Contains(lineText, StringComparison.Ordinal)) + 1;
        Assert.True(lineNumber > 0, $"'{lineText}' not found in {fileName}");

        var statements = project.InstrumentationMap.StatementMappings;
        var statementId = Enumerable.Range(0, statements.Count)
            .Single(id => statements[id].FileId == fileIndex && statements[id].Span.StartLine == lineNumber);

        return (fileIndex, statementId);
    }
}
