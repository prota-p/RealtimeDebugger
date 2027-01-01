using Bunit;
using RealtimeDebugger.UI.Components.Scope;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Scope;

/// <summary>Verifies the DOM drawn by one row of the Explorer tree (the part alone, without DI).</summary>
public sealed class ScopeRowViewTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void ScopeRowView_ShouldExposeIdentityHeatAndSelection_AsDataAttributes()
    {
        using var context = new BunitContext();

        var cut = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, FileRow(new HeatSummary(7, 3, 4), selected: true))
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.OnSelect, _ => { }));

        var row = cut.Find("[data-scope-kind]");
        Assert.Equal("file", row.GetAttribute("data-scope-kind"));
        Assert.Equal(RunId.ToString(), row.GetAttribute("data-run-id"));
        Assert.Equal(BuildId.ToString(), row.GetAttribute("data-build-id"));
        Assert.Equal("3", row.GetAttribute("data-file-index"));
        Assert.Equal("7", row.GetAttribute("data-intensity"));
        Assert.Equal("75", row.GetAttribute("data-hit-ratio"));
        Assert.Equal("true", row.GetAttribute("data-selected"));
        Assert.Null(row.GetAttribute("data-expanded"));
    }

    /// <summary>The held marks do not mix infinite and finite; if there are both, two are shown side by side (infinite first). The shapes are infinite = a round pause, finite = a round clock. The number is threads, and the breakdown is on hover. Not shown when 0 (neither attribute nor mark).</summary>
    [Fact]
    public void ScopeRowView_ShouldShowHeldMarks_PerKind_OnlyWhenThreadsAreHeld()
    {
        using var context = new BunitContext();

        var held = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, FileRow(HeatSummary.Cold, selected: false) with { Held = new HeldCount(3, 1) })
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.HeldTitle, count => $"{count.Infinite}+{count.Finite}")
            .Add(p => p.OnSelect, _ => { }));
        var none = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, FileRow(HeatSummary.Cold, selected: false))
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.OnSelect, _ => { }));

        var row = held.Find("[data-scope-kind]");
        Assert.Equal(("3", "1"), (row.GetAttribute("data-held-infinite"), row.GetAttribute("data-held-finite")));
        var marks = held.FindAll("[data-held-mark]");
        Assert.Equal([("infinite", "3"), ("finite", "1")], marks.Select(mark => (mark.GetAttribute("data-held-mark"), mark.GetAttribute("data-held-threads"))));
        Assert.Equal(["3", "1"], marks.Select(mark => mark.TextContent.Trim()));
        Assert.Equal(["#rtd-mark-wait-infinite", "#rtd-mark-wait-finite"], marks.Select(mark => mark.QuerySelector("use")!.GetAttribute("href")));
        Assert.Equal("3+1", marks[0].ParentElement!.GetAttribute("title"));
        Assert.Null(none.Find("[data-scope-kind]").GetAttribute("data-held-infinite"));
        Assert.Null(none.Find("[data-scope-kind]").GetAttribute("data-held-finite"));
        Assert.Empty(none.FindAll("[data-held-mark]"));
    }

    [Fact]
    public void ScopeRowView_ShouldShowUnboundBadge_WithTitle_OnlyWhenPositive()
    {
        using var context = new BunitContext();

        var cut = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, FileRow(HeatSummary.Cold, selected: false) with { UnboundCount = 3 })
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.UnboundTitle, count => $"{count} unbound")
            .Add(p => p.OnSelect, _ => { }));

        Assert.Equal("3", cut.Find("[data-scope-kind]").GetAttribute("data-unbound-count"));
        Assert.Equal("3 unbound", cut.Find("[data-badge=unbound]").GetAttribute("title"));
    }

    [Fact]
    public void ScopeRowView_ShouldRaiseSelect_WhenClicked()
    {
        using var context = new BunitContext();
        ScopeNode? selected = null;

        var cut = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, FileRow(HeatSummary.Cold, selected: false))
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.OnSelect, node => selected = node));

        cut.Find("[data-scope-kind]").Click();

        Assert.Equal(3, selected!.Key.FileIndex);
    }

    /// <summary>Toggling the expansion is a separate operation from selecting the row (it does not propagate to the row click).</summary>
    [Fact]
    public void ScopeRowView_ShouldRaiseToggle_WithoutSelect_WhenExpanderIsClicked()
    {
        using var context = new BunitContext();
        var selected = 0;
        ScopeNode? toggled = null;

        var cut = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, RunRow(isRunning: true, expanded: true))
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.OnSelect, _ => selected++)
            .Add(p => p.OnToggle, node => toggled = node));

        Assert.Equal("true", cut.Find("[data-scope-kind]").GetAttribute("data-expanded"));
        cut.Find("[data-scope-action='toggle']").Click();

        Assert.NotNull(toggled);
        Assert.Equal(0, selected);
    }

    /// <summary>
    /// A project without a `ProjectStableKey` cannot be named from the configuration. `!` is overlaid on the granularity mark of the project row (state type), with the reason on hover.
    /// Even with several reasons (no key, unreadable), there is one `!`, and they are listed on hover separated by line breaks.
    /// </summary>
    [Fact]
    public void ScopeRowView_ShouldMarkProjectWithoutStableKey()
    {
        using var context = new BunitContext();
        var row = new ScopeRow(
            new ScopeNode(ScopeNodeKey.Project(RunId, BuildId), Depth: 1, "App", HasChildren: true, IsExpanded: true),
            HeatSummary.Cold, IsRunning: true, IsSelected: false, IsProjectKeyMissing: true);

        var cut = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, row)
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.ProjectKeyMissingTitle, "no key")
            .Add(p => p.OnSelect, _ => { }));

        Assert.Equal("true", cut.Find("[data-scope-kind]").GetAttribute("data-project-key-missing"));
        Assert.Equal("no key", cut.Find("[data-mark-overlay=problem]").GetAttribute("title"));
        Assert.Equal("rtd-icon-project", cut.Find("[data-mark-overlay=problem] .state-overlay-mark use").GetAttribute("href")![1..]);

        cut.Render(parameters => parameters
            .Add(p => p.Row, row with { IsUnreadable = true })
            .Add(p => p.UnreadableTitle, "unreadable"));
        Assert.Equal("no key\nunreadable", Assert.Single(cut.FindAll("[data-mark-overlay=problem]")).GetAttribute("title"));
    }

    /// <summary>An ended run is not removed from the display, only marked (ui/overview.md「システム起因の関心遷移」).</summary>
    [Fact]
    public void ScopeRowView_ShouldShowTerminatedBadge_OnlyWhenRunIsNotRunning()
    {
        using var context = new BunitContext();

        var terminated = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, RunRow(isRunning: false, expanded: true))
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.OnSelect, _ => { }));
        Assert.Contains("terminated", terminated.Markup);

        var running = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, RunRow(isRunning: true, expanded: true))
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.OnSelect, _ => { }));
        Assert.DoesNotContain("terminated", running.Markup);
    }

    /// <summary>The attributes of the run vocabulary (whether alive, Focus) are only on run rows. An ambiguous successor and the lag of the screen's copy are shown with a mark and text.</summary>
    [Fact]
    public void ScopeRowView_ShouldExposeRunMarks_OnRunRowsOnly()
    {
        using var context = new BunitContext();

        var run = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, RunRow(isRunning: false, expanded: false) with { IsFocused = true, SuccessorCandidates = 0, DisplayLag = RunDisplayLag.Behind })
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.AmbiguousLabel, count => $"{count} candidates")
            .Add(p => p.DisplayLagLabel, "behind")
            .Add(p => p.DisplayLagTitle, lag => lag.ToString())
            .Add(p => p.OnSelect, _ => { }));
        var file = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, FileRow(HeatSummary.Cold, selected: false))
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.OnSelect, _ => { }));

        var row = run.Find("[data-scope-kind]");
        Assert.Equal(("false", "true", "0", "behind"), (row.GetAttribute("data-run-running"), row.GetAttribute("data-run-focused"), row.GetAttribute("data-run-candidates"), row.GetAttribute("data-display-lag")));
        Assert.Equal("0 candidates", run.Find("[data-run-badge=ambiguous]").TextContent);
        Assert.Equal("Behind", run.Find("[data-run-badge=displayLag]").GetAttribute("title"));
        var fileRow = file.Find("[data-scope-kind]");
        Assert.Null(fileRow.GetAttribute("data-run-running"));
        Assert.Null(fileRow.GetAttribute("data-run-focused"));
    }

    private static ScopeRow FileRow(HeatSummary heat, bool selected) =>
        new(new ScopeNode(ScopeNodeKey.File(RunId, BuildId, 3), Depth: 1, "Program.cs", HasChildren: false, IsExpanded: false), heat, IsRunning: true, selected);

    private static ScopeRow RunRow(bool isRunning, bool expanded) =>
        new(new ScopeNode(ScopeNodeKey.Run(RunId), Depth: 0, "ConsoleApp1", HasChildren: true, expanded), HeatSummary.Cold, isRunning, IsSelected: false);
}
