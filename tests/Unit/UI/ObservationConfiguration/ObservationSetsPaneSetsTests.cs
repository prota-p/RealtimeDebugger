using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.ObservationConfiguration;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using static RealtimeDebugger.Tests.Fixtures.UI.StubDebuggerRequests;
using static RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration.ObservationSetsPaneHarness;
using static RealtimeDebugger.Tests.Unit.UI.Support.UiProjectStateBuilder;

namespace RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration;

/// <summary>Sets in the observation sets pane: creating (`+` in the bar. A created set becomes the current set at once), the name in the heading (the current set), and the menu of the set (`⋯` of the heading, right-click, right-click in the `▾` list).</summary>
public sealed class ObservationSetsPaneSetsTests
{
    /// <summary>
    /// A set is added with `+` in the bar: a click shows the name input, Enter creates the set, and once accepted it becomes the current set at once (the id is decided from the name by the same rule as the debugger). The input closes.
    /// Esc, and leaving the input empty, close it without a request.
    /// </summary>
    [Fact]
    public void CreateSet_ShouldOpenANameInputFromThePlus_AndMakeTheCreatedSetCurrent()
    {
        using var context = CreateContext(out var requests, out _, out _);
        var cut = context.Render<ObservationSetsPane>();
        Assert.Empty(cut.FindAll("[data-set-create-input]"));

        cut.Find("[data-config-action=createSet]").Click();
        cut.Find("[data-set-create-input]").Input("Typo");
        cut.Find("[data-set-create-input]").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-set-create-input]")), UnitTimeouts.Hang);

        cut.Find("[data-config-action=createSet]").Click();
        cut.Find("[data-set-create-input]").Blur();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-set-create-input]")), UnitTimeouts.Hang);
        Assert.Empty(requests.ObservationConfigurationCalls);

        cut.Find("[data-config-action=createSet]").Click();
        cut.Find("[data-set-create-input]").Input("Order flow");
        cut.Find("[data-set-create-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Equal(
            [(ObservationConfigurationOperation.CreateSet, string.Empty, (string?)"Order flow"), (ObservationConfigurationOperation.SetCurrentSet, "order-flow", null)],
            requests.ObservationConfigurationCalls.Select(call => (call.Operation, call.SetId, call.Name))), UnitTimeouts.Hang);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-set-create-input]")), UnitTimeouts.Hang);
    }

    /// <summary>
    /// The name in the heading (the current set) is always an input, and typing and committing (Enter) changes it. A request is made only for a non-empty name different from the current one.
    /// The id does not change, and the draft is discarded once accepted. If the name and id differ, the hover of the input tells the id.
    /// </summary>
    [Fact]
    public void CommitName_ShouldRenameTheCurrentSet_WhenTheNameChanges()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Set("probe") with { Name = "Probe" }], "probe"));
        var cut = context.Render<ObservationSetsPane>();
        const string NameInput = $"{SetItem}[data-set-id='probe'] [data-set-name-input]";

        Assert.Equal("Probe", cut.Find(NameInput).GetAttribute("value"));
        Assert.Contains("probe", cut.Find(NameInput).GetAttribute("title"));
        Assert.Empty(cut.FindAll($"{SetItem} [data-config-action=applyName]"));

        cut.Find(NameInput).Input("  ");
        cut.Find(NameInput).KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Assert.Empty(requests.ObservationConfigurationCalls);

        cut.Find(NameInput).Input("Checkout probe");
        cut.Find(NameInput).KeyDown(new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ObservationConfigurationOperation.RenameSet, "probe", "Checkout probe"), (call.Operation, call.SetId, call.Name));
        }, UnitTimeouts.Hang);
        // It was accepted, so the draft disappears and the input returns to the current value of the intent (still Probe).
        cut.WaitForAssertion(() => Assert.Equal("Probe", cut.Find(NameInput).GetAttribute("value")), UnitTimeouts.Hang);
    }

    /// <summary>Leaving the input also commits. Esc discards the draft without a request and returns to the current name.</summary>
    [Fact]
    public void NameInput_ShouldCommitOnBlur_AndRevertOnEscape()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Set("probe") with { Name = "Probe" }], "probe"));
        var cut = context.Render<ObservationSetsPane>();
        const string NameInput = $"{SetItem}[data-set-id='probe'] [data-set-name-input]";

        cut.Find(NameInput).Input("Typo");
        cut.Find(NameInput).KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => Assert.Equal("Probe", cut.Find(NameInput).GetAttribute("value")), UnitTimeouts.Hang);
        Assert.Empty(requests.ObservationConfigurationCalls);

        cut.Find(NameInput).Input("Checkout probe");
        cut.Find(NameInput).Blur();
        cut.WaitForAssertion(() => Assert.Equal("Checkout probe", Assert.Single(requests.ObservationConfigurationCalls).Name), UnitTimeouts.Hang);
    }

    /// <summary>If the current set changes while a name is half typed, the draft is discarded (never sent as the name of another set).</summary>
    [Fact]
    public void NameDraft_ShouldBeDropped_WhenTheCurrentSetChanges()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Set("probe") with { Name = "Probe" }, Set("other") with { Name = "Other" }], "probe"));
        var cut = context.Render<ObservationSetsPane>();

        cut.Find("[data-set-name-input]").Input("Half typed");
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Set("probe") with { Name = "Probe" }, Set("other") with { Name = "Other" }], "other"));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));

        cut.WaitForAssertion(() => Assert.Equal("Other", cut.Find($"{SetItem}[data-set-id='other'] [data-set-name-input]").GetAttribute("value")), UnitTimeouts.Hang);
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    /// <summary>
    /// The heading is a set target: the set mark at its head, and `⋯` instead of a delete button. `⋯` and right-click open the same menu of the set at the clicked point (it is the current set, so there is no `Switch to this set`).
    /// `Rename…` edits in the name input of the heading without a popover (because the text is shown in the heading).
    /// </summary>
    [Fact]
    public void Heading_ShouldCarryTheSetMark_AndOpenTheSetMenuFromMoreAndRightClick()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Default(), Set("probe", Row(ProjectKey, 0)) with { Name = "Probe" }], "probe"));
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();
        var heading = cut.Find($"{SetItem}[data-set-id='probe']");
        List<string?> Operations() => [.. surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation"))];

        Assert.Equal("set", heading.GetAttribute("data-op-target"));
        Assert.NotNull(heading.QuerySelector(".set-heading-main [data-mark=set]"));
        Assert.Empty(cut.FindAll($"{SetItem} [data-config-action=remove]"));

        cut.Find($"{SetItem} [data-config-action=more]").Click(new MouseEventArgs { ClientX = 200, ClientY = 30 });
        Assert.Contains("left: 200px", surface.Find("[data-operation-menu]").GetAttribute("style"));
        Assert.Equal(["renameSet", "editSetNote", "deleteSet"], Operations());
        surface.Find(".popover-catcher").Click();

        cut.Find(SetItem).ContextMenu(new MouseEventArgs { ClientX = 150, ClientY = 35 });
        Assert.Contains("left: 150px", surface.Find("[data-operation-menu]").GetAttribute("style"));
        Assert.Equal(["renameSet", "editSetNote", "deleteSet"], Operations());
        surface.Find("[data-operation=renameSet]").Click();

        Assert.Empty(surface.FindAll("[data-operation-menu]"));
        Assert.Empty(surface.FindAll("[data-operation-input]"));
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    /// <summary>
    /// Right-click on an item of the `▾` list closes the list and opens the menu of that set (if it is not the current set, `Switch to this set` comes first).
    /// The text is not shown in place, so `Rename…` edits in a nearby input filled with the current name.
    /// </summary>
    [Fact]
    public void ChoiceRightClick_ShouldCloseTheChooser_AndOpenThatSetsMenu()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Default(), Set("probe") with { Name = "Probe" }], ObservationSet.DefaultId));
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find($"{SetItem} [data-config-action=chooseSet]").Click();
        Assert.Equal("set", cut.Find("[data-set-choice='probe']").GetAttribute("data-op-target"));
        cut.Find("[data-set-choice='probe']").ContextMenu(new MouseEventArgs { ClientX = 90, ClientY = 70 });

        Assert.Empty(cut.FindAll("[data-set-chooser]"));
        Assert.Equal(["switchToSet", "renameSet", "editSetNote", "deleteSet"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find("[data-operation=renameSet]").Click();
        Assert.Equal("Probe", surface.Find("[data-operation-input=renameSet] [data-operation-text]").GetAttribute("value"));
        surface.Find("[data-operation-text]").Input("Checkout");
        surface.Find("[data-operation-text]").KeyDown("Enter");

        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ObservationConfigurationOperation.RenameSet, "probe", "Checkout"), (call.Operation, call.SetId, call.Name));
        }, UnitTimeouts.Hang);
    }


    /// <summary>`Delete set` of the heading confirms only for a set with rows. For an empty set, the request is made as is. What is deleted is the current set in the heading (that `default` becomes current after the deletion is a rule of the debugger).</summary>
    [Fact]
    public void RemoveSet_ShouldConfirm_OnlyWhenTheSetHasRows()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Set("empty"), Set("probe", Row(ProjectKey, 0))], "empty"));
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find($"{SetItem}[data-set-id='empty'] [data-config-action=more]").Click();
        surface.Find("[data-operation=deleteSet]").Click();
        Assert.Empty(surface.FindAll("[data-operation-confirm]"));
        cut.WaitForAssertion(() => Assert.Equal((ObservationConfigurationOperation.RemoveSet, "empty"), (Assert.Single(requests.ObservationConfigurationCalls).Operation, requests.ObservationConfigurationCalls[0].SetId)), UnitTimeouts.Hang);

        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Set("empty"), Set("probe", Row(ProjectKey, 0))], "probe"));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
        cut.WaitForAssertion(() => cut.Find($"{SetItem}[data-set-id='probe']"), UnitTimeouts.Hang);
        cut.Find($"{SetItem}[data-set-id='probe'] [data-config-action=more]").Click();
        surface.Find("[data-operation=deleteSet]").Click();
        var message = surface.Find("[data-operation-confirm=deleteSet] .operation-message").TextContent;
        Assert.Contains("'probe'", message);
        Assert.Contains("with 1 row?", message);
        surface.Find("[data-operation-confirm]").KeyDown("Escape");
        Assert.Empty(surface.FindAll("[data-operation-confirm]"));
        Assert.Single(requests.ObservationConfigurationCalls);

        cut.Find($"{SetItem}[data-set-id='probe'] [data-config-action=more]").Click();
        surface.Find("[data-operation=deleteSet]").Click();
        surface.Find("[data-operation-confirm-choice=remove]").Click();
        cut.WaitForAssertion(() => Assert.Equal((ObservationConfigurationOperation.RemoveSet, "probe"), (requests.ObservationConfigurationCalls[^1].Operation, requests.ObservationConfigurationCalls[^1].SetId)), UnitTimeouts.Hang);
        Assert.Equal(2, requests.ObservationConfigurationCalls.Count);
    }
}
