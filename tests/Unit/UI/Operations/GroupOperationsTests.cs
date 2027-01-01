using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.Tests.Fixtures.Observation;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.UI.Operations.Menus;

namespace RealtimeDebugger.Tests.Unit.UI.Operations;

/// <summary>
/// The operation menus of groups (observation set, `Screenshot`) and places (project, file, method) (unit tests): from the intent, only the items possible now are listed in a fixed order.
/// <c>OperationSurfacePaneGroupsTests</c> covers the names of the items and what a click requests.
/// </summary>
public sealed class GroupOperationsTests
{
    private const string Key = "src/App";
    private static readonly Guid RunId = Guid.NewGuid();
    private static readonly Guid BuildId = Guid.NewGuid();
    private static readonly ProjectPlaceOperationTarget Project = new(RunId, BuildId, "App", Key, @"C:\repo\src\App");

    /// <summary>
    /// The menu of an observation set: if it is not the current set, `Switch to this set` comes first. Edit the name and note, delete. `default` has no delete item (it always exists).
    /// Deleting a set with rows has the danger mark (it confirms); an empty set does not.
    /// </summary>
    [Fact]
    public void SetMenu_ShouldOfferSwitchingOnlyForOtherSets_AndNeverDeleteTheDefault()
    {
        var accepted = AcceptedObservationConfiguration.FromSets([Default(Row(Key, 0)), Set("probe", Row(Key, 1)), Set("empty")], "probe");

        Assert.Equal(
            "SwitchToSet:Go RenameSet:Edit EditSetNote:Edit",
            Items(ObservationSetOperations.Menu(new ObservationSetOperationTarget(ObservationSet.DefaultId), accepted)));
        Assert.Equal(
            "RenameSet:Edit EditSetNote:Edit DeleteSet:Remove!",
            Items(ObservationSetOperations.Menu(new ObservationSetOperationTarget("probe"), accepted)));
        Assert.Equal(
            "SwitchToSet:Go RenameSet:Edit EditSetNote:Edit DeleteSet:Remove",
            Items(ObservationSetOperations.Menu(new ObservationSetOperationTarget("empty"), accepted)));
        Assert.Empty(ObservationSetOperations.Menu(new ObservationSetOperationTarget("gone"), accepted));
    }

    /// <summary>The menu of a `Screenshot` is `Target…`, `Remove` (no confirmation). If the project has none, no menu is made.</summary>
    [Fact]
    public void ScreenshotMenu_ShouldOfferTargetAndRemove_OnlyWhenItExists()
    {
        var accepted = ObservationConfigurationTestData.Screenshots(new ScreenshotEntry(Key, ScreenshotTargetKind.Process));

        Assert.Equal("ScreenshotTarget:Edit RemoveScreenshot:Remove", Items(ObservationSetOperations.Screenshot(new ScreenshotOperationTarget(Key), accepted)));
        Assert.Empty(ObservationSetOperations.Screenshot(new ScreenshotOperationTarget("src/Other"), accepted));
    }

    /// <summary>
    /// The menu of a project: go, add (when there is no `Screenshot`), copy. If there is a `Screenshot`, the `Screenshot` section follows the project section (its content is the same as the menu of the `Screenshot` itself).
    /// </summary>
    [Fact]
    public void ProjectMenu_ShouldAddAScreenshotSection_WhenTheProjectHasOne()
    {
        var bare = PlaceOperations.Menu(Project, AcceptedObservationConfiguration.Empty, canRequestIntent: true);
        Assert.Equal("FilterTraceLogHere:Go AddScreenshot:Add CopyPath:Copy", Items(bare));

        var accepted = ObservationConfigurationTestData.Screenshots(new ScreenshotEntry(Key, ScreenshotTargetKind.Desktop));
        var sections = PlaceOperations.Menu(Project, accepted, canRequestIntent: true);

        Assert.Equal([Project, new ScreenshotOperationTarget(Key)], sections.Select(section => (OperationTarget)section.Target));
        Assert.Equal("FilterTraceLogHere:Go CopyPath:Copy", Items([sections[0]]));
        Assert.Equal(sections[1].Items, Assert.Single(ObservationSetOperations.Screenshot(new ScreenshotOperationTarget(Key), accepted)).Items);
    }

    /// <summary>When the intent cannot be requested (during a Recording, a project without a key), the items to add / edit a `Screenshot` are not shown. Go and copy are shown.</summary>
    [Fact]
    public void ProjectMenu_ShouldLeaveOutIntentItems_WhenIntentCannotBeRequested()
    {
        var accepted = ObservationConfigurationTestData.Screenshots(new ScreenshotEntry(Key, ScreenshotTargetKind.Desktop));

        Assert.Equal("FilterTraceLogHere:Go CopyPath:Copy", Items(PlaceOperations.Menu(Project, accepted, canRequestIntent: false)));
        Assert.Equal("FilterTraceLogHere:Go CopyPath:Copy", Items(PlaceOperations.Menu(Project with { ProjectStableKey = null }, AcceptedObservationConfiguration.Empty, canRequestIntent: true)));
    }

    /// <summary>A file has go, `Copy path`; a method has go, `Copy name` (1 section).</summary>
    [Fact]
    public void FileAndMethodMenus_ShouldGoAndCopy()
    {
        Assert.Equal(
            "FilterTraceLogHere:Go CopyPath:Copy",
            Items(PlaceOperations.Menu(new FilePlaceOperationTarget(RunId, BuildId, 0, "Program.cs"), AcceptedObservationConfiguration.Empty, canRequestIntent: false)));
        Assert.Equal(
            "FilterTraceLogHere:Go CopyName:Copy",
            Items(PlaceOperations.Menu(new MethodPlaceOperationTarget(RunId, BuildId, 0, 1, "Program.Main()"), AcceptedObservationConfiguration.Empty, canRequestIntent: false)));
    }

    // Lists kind:group (the danger mark is !) across the sections.
    private static string Items(IReadOnlyList<OperationSection> sections) =>
        string.Join(" ", sections.SelectMany(section => section.Items).Select(item => $"{item.Kind}:{item.Group}{(item.IsDanger ? "!" : null)}"));
}
