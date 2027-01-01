using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>Holds what is missing in the current display of a project (the seek target is outside the recorded range of the project, the snapshot and the Map disagree), distinguished from "none" of heat and values.</summary>
public sealed class RunProjectStateDisplayGapTests
{
    /// <summary>Outside the range, clears the previous values and adds a mark, and removes the mark when a snapshot can next be placed.</summary>
    [Fact]
    public void ClearOutsideRecordedRange_ShouldDropPreviousValues_UntilTheNextSnapshot()
    {
        var project = Project(statementCount: 2);
        project.ApplySnapshot(UiProjectStateBuilder.HitSnapshot(statementCount: 2));
        Assert.Equal(1UL, project.LastHitSeqOfStatement(0));
        Assert.Null(project.DisplayGap);

        project.ClearOutsideRecordedRange();

        Assert.Equal(0UL, project.LastHitSeqOfStatement(0));
        Assert.Equal(ProjectDisplayGap.OutsideRecordedRange, project.DisplayGap);

        project.ApplySnapshot(UiProjectStateBuilder.HitSnapshot(statementCount: 2));
        Assert.Null(project.DisplayGap);
    }

    /// <summary>A mismatch in length between the snapshot and the Map is an inconsistency of RTD itself. Adds a coarse mark so that "not executed" for the mismatched part does not look like a fact.</summary>
    [Fact]
    public void ApplySnapshot_ShouldMarkInternalInconsistency_WhenTheSnapshotIsShorterThanTheMap()
    {
        var project = Project(statementCount: 2);

        project.ApplySnapshot(UiProjectStateBuilder.HitSnapshot(statementCount: 1));

        Assert.Equal(ProjectDisplayGap.InternalInconsistency, project.DisplayGap);
    }

    /// <summary>A snapshot inside a range where value recordings were discarded has the range that could not be folded. When values are cleared for being outside the range, the range is cleared too (the out-of-range notice bar tells it).</summary>
    [Fact]
    public void ApplySnapshot_ShouldKeepTheTraceUnknownRange_UntilItIsCleared()
    {
        var project = Project(statementCount: 2);

        project.ApplySnapshot(UiProjectStateBuilder.DroppedTraceSnapshot());

        Assert.Equal(new TickSeqRange(1, 1), project.TraceUnknownRange);
        Assert.Equal(LatestTraceStatus.Unknown, project.LatestValueStatusOf(0));

        project.ClearOutsideRecordedRange();

        Assert.Null(project.TraceUnknownRange);
        Assert.NotEqual(LatestTraceStatus.Unknown, project.LatestValueStatusOf(0));
    }

    private static RunProjectState Project(int statementCount)
    {
        var builder = new UiProjectStateBuilder().WithFile("A.cs");
        for (var i = 0; i < statementCount; i++)
        {
            builder.WithStatement(fileIndex: 0, startLine: i + 1, endLine: i + 1);
        }

        return builder.Build().Projects.Single();
    }
}
