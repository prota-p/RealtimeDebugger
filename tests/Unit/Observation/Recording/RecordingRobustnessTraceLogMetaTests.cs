using System.Text.Json.Nodes;
using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Public.Recording;
using static RealtimeDebugger.Tests.Unit.Observation.Recording.RecordingRobustnessHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>If the meta of the trace-log extract (the loss ranges and the state at the start) is broken, it is not read as "no loss" or "no value"; the project is treated as unreadable.</summary>
public sealed class RecordingRobustnessTraceLogMetaTests : IDisposable
{
    private readonly RecordingRobustnessHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    /// <summary>
    /// Even if `gaps` in the meta of the trace-log extract is null, contains null, or has the wrong form, opening does not crash. But the loss ranges are unknown, so
    /// the project is not read as "no loss"; it is treated as unreadable (broken) (the Recording itself opens).
    /// </summary>
    [Theory]
    [Trait("Threat", "recording-robustness")]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[[1]]")]
    public async Task OpenRecording_ShouldMarkTheProjectBroken_WhenTheTraceLogGapsAreBroken(string gaps)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        RewriteTraceLogMeta(recordingDirectory, meta => meta["gaps"] = JsonNode.Parse(gaps));

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(lease);
        Assert.Null(readService.CaptureActivityTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, 100));
        Assert.Equal(RecordingProjectReadStatus.Broken, readService.GetRecordingProject(Path.GetFileName(recordingDirectory), RunId, BuildId)?.Status);
    }

    /// <summary>
    /// With a meta whose Latest Recorded Values at the start (`atStart.latest`) are missing, broken, or contain the same statement twice, the values before the range would be read as "absent", so
    /// the project is treated as unreadable (broken) (the Recording itself opens).
    /// </summary>
    [Theory]
    [Trait("Threat", "recording-robustness")]
    [InlineData(null)]
    [InlineData("""[{"tick":1,"at":"2026-09-06T12:00:01+00:00","stmtId":0,"thread":1}]""")]
    [InlineData("""[{"tick":1,"at":"2026-09-06T12:00:01+00:00","stmtId":0,"thread":1,"locals":[]},{"tick":2,"at":"2026-09-06T12:00:01+00:00","stmtId":0,"thread":1,"locals":[]}]""")]
    public async Task OpenRecording_ShouldMarkTheProjectBroken_WhenTheLatestValuesAtTheStartAreBroken(string? latest)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        RewriteTraceLogMeta(recordingDirectory, meta =>
        {
            var atStart = meta["atStart"]!.AsObject();
            if (latest is null)
            {
                atStart.Remove("latest");
            }
            else
            {
                atStart["latest"] = JsonNode.Parse(latest);
            }
        });

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(lease);
        Assert.Equal(RecordingProjectReadStatus.Broken, readService.GetRecordingProject(Path.GetFileName(recordingDirectory), RunId, BuildId)?.Status);
    }

    private static void RewriteTraceLogMeta(string recordingDirectory, Action<JsonNode> rewrite)
    {
        var path = Path.Combine(ProjectDirectory(recordingDirectory), RecordingFileLayout.TraceLogExtractFileName);
        var lines = File.ReadAllLines(path);
        var meta = JsonNode.Parse(lines[0])!;
        rewrite(meta);
        lines[0] = meta.ToJsonString();
        File.WriteAllLines(path, lines);
    }
}
