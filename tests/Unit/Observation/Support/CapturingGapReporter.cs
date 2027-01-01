using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Tests.Unit.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.Support;

/// <summary>Collects the marks "could not be written to the session" left by the writers of the session (accessed from the background loop of the writer and the test thread).</summary>
internal sealed class CapturingGapReporter : ISessionOutputGapReporter
{
    private readonly Lock _gate = new();
    private readonly List<(Guid RunId, Guid? BuildId, string? ProjectName)> _reports = [];

    public IReadOnlyList<(Guid RunId, Guid? BuildId, string? ProjectName)> Reports
    {
        get { lock (_gate) { return [.. _reports]; } }
    }

    public void ReportNotWrittenToSession(Guid runId, Guid? buildId, string? projectName, string detail)
    {
        lock (_gate)
        {
            _reports.Add((runId, buildId, projectName));
        }
    }

    /// <summary>Waits until the marks reach the given count (observing the marks of the background loop). If they do not, it fails at the limit.</summary>
    public async Task WaitForReportCountAsync(int expectedCount)
    {
        using var hang = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        hang.CancelAfter(UnitTimeouts.Hang);
        while (Reports.Count < expectedCount)
        {
            hang.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }
}
