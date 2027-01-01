using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.QuickJump;
using RealtimeDebugger.UI.Components.Shared;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Unit.UI.Toolbar.ToolbarPaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Toolbar;

/// <summary>The quick jump opened by the toolbar: the entry button and key, narrowing by input, changing the file / method of the Focus and closing by ↑ ↓ and Enter or a click, and closing without changing anything by Esc. For the matching rules, see QuickJumpProjectionTests.</summary>
public sealed class ToolbarPaneQuickJumpTests
{
    private static readonly Guid JumpRunId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid JumpBuildId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    /// <summary>When opened by the button, the input is empty, so only files are listed. Input narrows them, and the matched characters are marked.</summary>
    [Fact]
    public void QuickJump_ShouldOpenWithFiles_AndNarrowByTheQuery()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        GiveJumpRun(store, focus);
        var cut = Render(context);
        Assert.Empty(cut.FindAll("[data-quick-jump=open]"));

        cut.Find("[data-toolbar-action=quick-jump]").Click();

        Assert.Equal(["file", "file"], cut.FindAll("[data-quick-jump-index]").Select(row => row.GetAttribute("data-quick-jump-kind")));
        Assert.Equal("true", cut.Find("[data-quick-jump-index='0']").GetAttribute("data-active"));
        Assert.All(cut.FindAll("[data-quick-jump-index] .heat-bar"), bar => Assert.NotEmpty(bar.GetAttribute("title")!));

        cut.Find("[data-quick-jump-input]").Input("handle");

        // A match inside a file name (OrderHandler.cs) is above the method (Handle(Order)). Program.cs does not match.
        var rows = cut.FindAll("[data-quick-jump-index]");
        Assert.Equal(
            [("file", "Orders/OrderHandler.cs"), ("method", "Handle(Order)")],
            rows.Select(row => (row.GetAttribute("data-quick-jump-kind"), row.QuerySelector(".quick-jump-label")!.TextContent)));
        Assert.All(rows, row => Assert.Equal(["Handle"], row.QuerySelectorAll("[data-match]").Select(span => span.TextContent)));
    }

    /// <summary>Moving the choice by ↓ and committing by Enter makes that file the Focus and closes.</summary>
    [Fact]
    public void QuickJump_ShouldSelectTheActiveFile_OnEnter()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        GiveJumpRun(store, focus);
        var cut = Render(context);
        cut.Find("[data-toolbar-action=quick-jump]").Click();

        var input = cut.Find("[data-quick-jump-input]");
        input.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal("true", cut.Find("[data-quick-jump-index='1']").GetAttribute("data-active"));
        cut.Find("[data-quick-jump-input]").KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        cut.Find("[data-quick-jump-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        Assert.Empty(cut.FindAll("[data-quick-jump=open]"));
        Assert.Equal((JumpRunId, (Guid?)JumpBuildId, (int?)1, (int?)null), (focus.RunId!.Value, focus.BuildId, focus.FileIndex, focus.MethodIndex));
    }

    /// <summary>Committing a method (the 2nd row) by clicking the row makes that method the Focus.</summary>
    [Fact]
    public void QuickJump_ShouldSelectTheMethod_OnClick()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        GiveJumpRun(store, focus);
        var cut = Render(context);
        cut.Find("[data-toolbar-action=quick-jump]").Click();
        cut.Find("[data-quick-jump-input]").Input("handle");

        cut.Find("[data-quick-jump-index='1']").Click();

        Assert.Empty(cut.FindAll("[data-quick-jump=open]"));
        Assert.Equal(((int?)1, (int?)0), (focus.FileIndex, focus.MethodIndex));
    }

    /// <summary>Esc (and the backdrop) closes without changing anything, and the input does not remain (starts from empty when opened again).</summary>
    [Fact]
    public void QuickJump_ShouldCloseWithoutChangingTheFocus_OnEscape_AndForgetTheQuery()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        GiveJumpRun(store, focus);
        var cut = Render(context);
        cut.Find("[data-toolbar-action=quick-jump]").Click();
        cut.Find("[data-quick-jump-input]").Input("handle");

        cut.Find("[data-quick-jump-input]").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        Assert.Empty(cut.FindAll("[data-quick-jump=open]"));
        Assert.Null(focus.FileIndex);
        cut.Find("[data-toolbar-action=quick-jump]").Click();
        Assert.Equal(string.Empty, cut.Find("[data-quick-jump-input]").GetAttribute("value") ?? string.Empty);
        Assert.Equal(2, cut.FindAll("[data-quick-jump-index]").Count);
    }

    /// <summary>Opens by the key shortcut too (ShortcutKeys receives it from JS). If there is no run, says there are no candidates.</summary>
    [Fact]
    public async Task QuickJump_ShouldOpenFromTheShortcutKey_AndSayThereIsNoRun()
    {
        using var context = CreateContext(out _, out _, out _);
        var cut = Render(context);

        await cut.InvokeAsync(() => cut.FindComponent<ShortcutKeys>().Instance.OnQuickJumpKeyAsync());

        Assert.Single(cut.FindAll("[data-quick-jump=open]"));
        Assert.Equal("0", cut.Find("[data-quick-jump-count]").GetAttribute("data-quick-jump-count"));
        Assert.NotEmpty(cut.FindComponent<QuickJumpPalette>().Find(".empty-state").TextContent.Trim());
    }

    /// <summary>1 run, 1 project, 2 files (1 method in the 2nd). The Focus is only on the run.</summary>
    private static void GiveJumpRun(StubObservationState store, FocusState focus)
    {
        var run = new RunState(JumpRunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(JumpBuildId, () => new RunProjectState(
            JumpBuildId,
            "App",
            InstrumentationMapFactory.Map(
                buildId: JumpBuildId,
                files:
                [
                    InstrumentationMapFactory.File("Program.cs"),
                    InstrumentationMapFactory.File("Orders/OrderHandler.cs", [InstrumentationMapFactory.Method("App.Orders.OrderHandler.Handle(Order)")]),
                ],
                statements: [InstrumentationMapFactory.Statement(fileId: 1, methodId: 0)]),
            ProjectSourceSnapshot.Unknown));
        store.Add(run);
        focus.SwitchRun(JumpRunId);
    }
}
