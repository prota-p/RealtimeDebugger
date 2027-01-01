using System.Net.Http.Json;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;
using RealtimeDebugger.Observation.Public.ControlApi;
using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.Tests.Integration.ControlApi;

/// <summary>Tools that read and check `GET /api/recordings` (the loaded Recordings, and whether they could be read).</summary>
internal static class ControlApiRecordingReports
{
    /// <summary>The report of the Recording. null if it is not loaded.</summary>
    public static async Task<OpenedRecordingReadReport?> FindAsync(HttpClient http, string recordingId, CancellationToken ct)
    {
        var response = await http.GetFromJsonAsync<RecordingListResponse>("/api/recordings", ControlApiJson.Options, ct);
        Assert.NotNull(response);
        return response.Recordings.SingleOrDefault(candidate => candidate.RecordingId == recordingId);
    }

    /// <summary>
    /// Only while the Recording is loaded, the Control API returns it and whether it could be read (the project and the node file).
    /// Returning the lease releases it (because it is the last one), and it disappears from the list.
    /// </summary>
    public static async Task AssertListedWhileOpenAsync(HttpClient http, IDisposable lease, string recordingId, Guid runId, Guid buildId, CancellationToken ct)
    {
        AssertFullyRead(await FindAsync(http, recordingId, ct), runId, buildId);
        lease.Dispose();
        Assert.Null(await FindAsync(http, recordingId, ct));
    }

    /// <summary>A Recording that is not broken: the project was read with no unreadable lines, and the node file was read or never existed.</summary>
    public static void AssertFullyRead(OpenedRecordingReadReport? report, Guid runId, Guid buildId)
    {
        Assert.NotNull(report);
        var run = Assert.Single(report.Runs, candidate => candidate.RunId == runId);
        var project = Assert.Single(run.Projects, candidate => candidate.BuildId == buildId);
        Assert.Equal((RecordingProjectReadStatus.Restored, RecordingMapState.Bundled, 0), (project.Status, project.MapState, project.UnreadableLines));
        Assert.Contains(run.ExecutionNodes.Status, new[] { RecordingExecutionNodesReadStatus.Restored, RecordingExecutionNodesReadStatus.NotRecorded });
        Assert.Equal(0, run.ExecutionNodes.UnreadableLines);
    }
}
