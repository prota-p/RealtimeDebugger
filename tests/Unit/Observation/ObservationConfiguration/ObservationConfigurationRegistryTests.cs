using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration;

public sealed class ObservationConfigurationRegistryTests
{
    [Fact]
    public void Current_ShouldStartAtRevisionZero_WithEmptyObservationConfiguration()
    {
        var registry = new ObservationConfigurationRegistry();

        Assert.Equal(0, registry.Current.Revision);
        Assert.True(registry.Current.Accepted.IsEmpty);
    }

    [Fact]
    public void Replace_ShouldPublishValueAndMonotonicallyIncreasingRevisionTogether()
    {
        var registry = new ObservationConfigurationRegistry();
        var firstObservationConfiguration = AcceptedObservationConfiguration.FromSets([Default(Row("apps/App", 1))]);
        var secondObservationConfiguration = AcceptedObservationConfiguration.FromSets([Default(Row("apps/App", 2))]);

        var first = registry.Replace(firstObservationConfiguration);
        var second = registry.Replace(secondObservationConfiguration);

        Assert.Equal(1, first.Revision);
        Assert.Same(firstObservationConfiguration, first.Accepted);
        Assert.Equal(2, second.Revision);
        Assert.Same(secondObservationConfiguration, second.Accepted);
        Assert.Same(second, registry.Current);
    }

    /// <summary>A set stays even when it becomes empty (only WithoutSet removes it). Every operation returns a new value and does not change the original value.</summary>
    [Fact]
    public void WithSet_ShouldReturnNewValue_AndKeepEmptySets_UntilWithoutSet()
    {
        var configuration = AcceptedObservationConfiguration.Empty.WithSet(Set("order-flow", Row("apps/App", 1)));

        var emptied = configuration.WithSet(Set("order-flow"));
        var removed = emptied.WithoutSet("order-flow");

        Assert.True(AcceptedObservationConfiguration.Empty.IsEmpty);
        Assert.Equal(1, Assert.Single(configuration.Sets["order-flow"].Rows).StatementId);
        Assert.Empty(emptied.TryGetSet("order-flow")!.Rows);
        Assert.True(removed.IsEmpty);
        Assert.Null(removed.TryGetSet("order-flow"));
    }

    /// <summary>`default` always exists. Even a configuration with nothing in it has an empty `default`, and removing it makes it empty again (the name and the note also return to as created).</summary>
    [Fact]
    public void DefaultSet_ShouldAlwaysExist_AndBecomeEmptyAgain_WhenRemoved()
    {
        var edited = AcceptedObservationConfiguration.Empty.WithSet(Default(Row("apps/App", 1)) with { Name = "Mine", Note = "mine" });

        var removed = edited.WithoutSet(ObservationSet.DefaultId);

        Assert.True(AcceptedObservationConfiguration.Empty.Sets[ObservationSet.DefaultId].IsPristine);
        Assert.True(AcceptedObservationConfiguration.FromSets([Set("order-flow")]).Sets.ContainsKey(ObservationSet.DefaultId));
        Assert.False(edited.Sets[ObservationSet.DefaultId].IsPristine);
        Assert.True(removed.Sets[ObservationSet.DefaultId].IsPristine);
        Assert.True(removed.IsEmpty);
    }

    /// <summary>Sets are ordered by id. The current set points to a set that exists; if it points to one that does not, it is `default`.</summary>
    [Fact]
    public void FromSets_ShouldOrderSetsById_AndPointTheCurrentSetAtAnExistingSet()
    {
        var configuration = AcceptedObservationConfiguration.FromSets([Set("order-flow"), Set("ai-probe"), Default()], "ai-probe");
        var missing = AcceptedObservationConfiguration.FromSets([Set("order-flow")], "gone");

        Assert.Equal(["ai-probe", "default", "order-flow"], configuration.Sets.Keys);
        Assert.Equal("ai-probe", configuration.CurrentSetId);
        Assert.Same(configuration.Sets["ai-probe"], configuration.CurrentSet);
        Assert.Equal(ObservationSet.DefaultId, missing.CurrentSetId);
        Assert.Equal(ObservationSet.DefaultId, AcceptedObservationConfiguration.Empty.CurrentSetId);
    }

    /// <summary>When the current set is removed, `default` is the current set. Adding or removing other sets does not change the current set.</summary>
    [Fact]
    public void WithoutSet_ShouldMakeTheDefaultSetCurrent_OnlyWhenTheCurrentSetIsRemoved()
    {
        var configuration = AcceptedObservationConfiguration.FromSets([Set("order-flow"), Set("ai-probe")]).WithCurrentSet("order-flow");

        Assert.Equal("order-flow", configuration.WithoutSet("ai-probe").WithSet(Set("other")).CurrentSetId);
        Assert.Equal(ObservationSet.DefaultId, configuration.WithoutSet("order-flow").CurrentSetId);
    }

    /// <summary>There is one `Screenshot` per project (placing one replaces it), and switching the current set does not change it. If there is one, the configuration is not empty.</summary>
    [Fact]
    public void Screenshots_ShouldBeOnePerProject_AndSurviveSwitchingTheCurrentSet()
    {
        var configuration = AcceptedObservationConfiguration.FromSets([Set("order-flow")])
            .WithScreenshot(WindowScreenshot("apps/App", "App"))
            .WithScreenshot(new ScreenshotEntry("apps/App", ScreenshotTargetKind.Desktop))
            .WithCurrentSet("order-flow");

        var screenshot = Assert.Single(configuration.Screenshots.Values);
        Assert.Equal(ScreenshotTargetKind.Desktop, screenshot.Target);
        Assert.False(AcceptedObservationConfiguration.Empty.WithScreenshot(screenshot).IsEmpty);
        Assert.Empty(configuration.WithoutScreenshot("apps/App").Screenshots);
    }
}
