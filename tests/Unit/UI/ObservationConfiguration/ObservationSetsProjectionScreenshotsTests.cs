using RealtimeDebugger.Tests.Fixtures.Observation;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using static RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration.ObservationSetsProjectionHarness;

namespace RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration;

/// <summary>The always-on group in the projection of the observation sets pane: one `Screenshot` per project, judged from the `Screenshot Coverage` of the focused run, whichever set is current.</summary>
public sealed class ObservationSetsProjectionScreenshotsTests
{
    /// <summary>The judgment of an always-on `Screenshot` comes from the `Screenshot Coverage` of the focused run, not from the Binding Report. Instead of a location, it holds the target and the title of the resolved window.</summary>
    [Fact]
    public void Build_ShouldJudgeAlwaysScreenshots_FromScreenshotCoverage()
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("Worker.cs")
            .WithStatement(0, startLine: 5, endLine: 5)
            .WithScreenshotCoverage(ScreenshotCoverageState.Capturing, "BlazorApp1 - Edge")
            .Build();
        var configuration = StateOf(AcceptedObservationConfiguration.FromSets([Default(Row("src/App", 0))], screenshots: [WindowScreenshot("src/App", "BlazorApp1", "msedge")]));

        var view = ObservationSetsProjection.Build(configuration, Root, run);

        Assert.Single(view.Rows);
        var screenshot = Assert.Single(view.Screenshots);
        Assert.Equal("src/App", screenshot.ProjectStableKey);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, screenshot.Binding);
        Assert.Equal("BlazorApp1 - Edge", screenshot.TargetTitle);
        Assert.Equal(ScreenshotTargetKind.Window, screenshot.Target);
        Assert.Equal("window: \"BlazorApp1\" (msedge)", ObservationSetsProjection.TargetText(screenshot.Target, screenshot.Window));
    }

    /// <summary>The always-on group is the same whichever set is current (`Screenshot`s are outside the sets). Problems in its judgments are not included in the number of problems in the heading (only problems of rows are counted).</summary>
    [Fact]
    public void Build_ShouldKeepTheAlwaysGroup_WhicheverSetIsCurrent()
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithScreenshotCoverage(ScreenshotCoverageState.Invalid)
            .Build();
        var screenshots = new[] { new ScreenshotEntry("src/App", ScreenshotTargetKind.Process) };
        var onDefault = StateOf(AcceptedObservationConfiguration.FromSets([Default(), Set("ai-probe")], screenshots: screenshots));
        var onProbe = StateOf(AcceptedObservationConfiguration.FromSets([Default(), Set("ai-probe")], "ai-probe", screenshots));

        var first = ObservationSetsProjection.Build(onDefault, Root, run);
        var second = ObservationSetsProjection.Build(onProbe, Root, run);

        Assert.Equal(first.Screenshots, second.Screenshots);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Invalid, second.Screenshots.Single().Binding);
        Assert.Equal((0, 0), (first.Heading.Problems, second.Heading.Problems));
    }

    public static TheoryData<ScreenshotCoverageState, ObservationConfigurationEntryBindingStatus, string?> CoverageStates => new()
    {
        { ScreenshotCoverageState.Capturing, ObservationConfigurationEntryBindingStatus.Bound, null },
        { ScreenshotCoverageState.Unbound, ObservationConfigurationEntryBindingStatus.Unbound, null },
        { ScreenshotCoverageState.Minimized, ObservationConfigurationEntryBindingStatus.Unbound, "minimized" },
        { ScreenshotCoverageState.Invalid, ObservationConfigurationEntryBindingStatus.Invalid, "invalid" },
    };

    [Theory]
    [MemberData(nameof(CoverageStates))]
    public void Build_ShouldMapCoverageStates_ToTheObservationSetsVocabulary(
        ScreenshotCoverageState state, ObservationConfigurationEntryBindingStatus expected, string? expectedReason)
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithScreenshotCoverage(state)
            .Build();
        var configuration = StateOf(ObservationConfigurationTestData.Screenshots(new ScreenshotEntry("src/App", ScreenshotTargetKind.Process)));

        var item = Assert.Single(ObservationSetsProjection.Build(configuration, Root, run).Screenshots);

        Assert.Equal(expected, item.Binding);
        Assert.Equal(expectedReason, item.BindingReason);
    }

    /// <summary>If the focused run is not running the project, there is no judgment (outside the run). The intent is shown even without a run.</summary>
    [Fact]
    public void Build_ShouldLeaveScreenshotItemsUnjudged_WhenTheRunHasNoCoverage()
    {
        var configuration = StateOf(ObservationConfigurationTestData.Screenshots(new ScreenshotEntry("src/App", ScreenshotTargetKind.Desktop)));

        var item = Assert.Single(ObservationSetsProjection.Build(configuration, Root, focusedRun: null).Screenshots);

        Assert.Null(item.Binding);
        Assert.Equal(ObservationConfigurationUnjudged.NotInRun, item.Unjudged);
        Assert.Null(item.TargetTitle);
        Assert.Equal("desktop", ObservationSetsProjection.TargetText(item.Target, item.Window));
    }

    [Fact]
    public void TargetText_ShouldAddTheLongEdge_OnlyWhenTheIntentHasOne()
    {
        var window = new WindowSelector("BlazorApp1", "msedge");

        Assert.Equal("process", ObservationSetsProjection.TargetText(ScreenshotTargetKind.Process, null, null));
        Assert.Equal("process · 640px", ObservationSetsProjection.TargetText(ScreenshotTargetKind.Process, null, 640));
        Assert.Equal("window: \"BlazorApp1\" (msedge) · 640px", ObservationSetsProjection.TargetText(ScreenshotTargetKind.Window, window, 640));
    }
}
