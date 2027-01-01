using System.Reflection;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Support;

/// <summary>
/// An accessor to the private snapshot cache of ProjectRuntimeState.
/// </summary>
/// <remarks>
/// The race where "a capture in progress during a configuration switch publishes a stale entry late"
/// cannot be reproduced deterministically with only the public API of the aggregate,
/// so instead of adding a test-only API on the product side, it is injected with limited reflection.
/// Its use is limited to deterministic reproduction of the race above (injecting a stale entry, observing its release by housekeeping)
/// and injecting a failure to store the snapshot, which the public API cannot cause (<c>ReportPublishFailed</c>).
/// Do not use it for tests that can be written with the public API (<c>CreateInspectionInput</c> and so on).
/// </remarks>
internal static class ProjectRuntimeStateInternals
{
    private const string SnapshotCacheFieldName = "_latestTraceValueSnapshotCache";

    public static LatestTraceValueSnapshotCache GetSnapshotCache(ProjectRuntimeState projectState)
    {
        var field = typeof(ProjectRuntimeState).GetField(SnapshotCacheFieldName, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException(
                $"{nameof(ProjectRuntimeState)} に private field '{SnapshotCacheFieldName}' が見つからない。製品側でリネームした場合はこのアクセサを追随させること。");
        return (LatestTraceValueSnapshotCache)field.GetValue(projectState)!;
    }
}
