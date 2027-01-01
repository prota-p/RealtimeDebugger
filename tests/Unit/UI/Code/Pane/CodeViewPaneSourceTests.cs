using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.Tests.Unit.UI.Code.Pane;

/// <summary>The boundary of "what Code draws from" (unit tests): a project with nothing to draw from shows only the notice bar, without lines. <c>SourceLocationProjectionTests</c> covers how the authority and drift are resolved.</summary>
public sealed class CodeViewPaneSourceTests
{
    private static readonly IReadOnlyList<string> SourceLines = ["a();", "b();"];

    /// <summary>With neither a Build Snapshot nor a root on the current disk, not one line can be drawn. A one-line notice bar (state kind) instead of lines. The authority is "absent".</summary>
    [Fact]
    [Trait("Spec", "Spec.Build.MissingSnapshotIsStated")]
    public void Pane_ShouldShowBuildSnapshotMissingNotice_AndNoLines()
    {
        using var context = CreateContext(out var store, out var focus, rootPath: string.Empty, buildSnapshotDirectory: null);

        var cut = context.Render<CodeViewPane>();

        Assert.NotEmpty(cut.Find("[data-notice='buildSnapshotMissing']").TextContent);
        Assert.Empty(cut.FindAll("[data-line]"));
        var pane = cut.Find("[data-pane-content=Code]");
        Assert.Equal("absent", pane.GetAttribute("data-source-authority"));
        Assert.Equal(focus.FileIndex.ToString(), pane.GetAttribute("data-file-index"));
        Assert.NotEmpty(store.Runs);
    }

    /// <summary>
    /// For a live project whose Build Snapshot lacks the file, the file on the current disk is drawn, and the notice bar says "not the source as of the build" even without drift.
    /// For a Recording (no root), only that file is not drawn, and it says "absent".
    /// </summary>
    [Theory]
    [InlineData(@"C:\repo\src\App", "disk", "sourceDrift")]
    [InlineData("", "absent", "buildSnapshotMissing")]
    public void Pane_ShouldSaySourceIsNotFromTheBuild_WhenTheSnapshotLacksTheFile(string rootPath, string authority, string notice)
    {
        using var context = CreateContext(out _, out _, rootPath, buildSnapshotDirectory: @"C:\repo\.rtd\session\builds\b", notInSnapshot: ["Program.cs"]);

        var cut = context.Render<CodeViewPane>();

        Assert.Equal(authority, cut.Find("[data-pane-content=Code]").GetAttribute("data-source-authority"));
        Assert.NotEmpty(cut.Find($"[data-notice='{notice}']").TextContent);
        Assert.Equal(authority == "disk", cut.FindAll("[data-line]").Count > 0);
    }

    /// <summary>For a file without a hash from the build, the pane does not say "no drift"; the notice bar says that it cannot be checked (even when the snapshot is drawn).</summary>
    [Fact]
    public void Pane_ShouldSayTheWorkingCopyCannotBeChecked_WhenTheBuildHasNoHash()
    {
        using var context = CreateContext(out _, out _, rootPath: @"C:\repo\src\App", buildSnapshotDirectory: @"C:\repo\.rtd\session\builds\b", drift: SourceDrift.Unverifiable);

        var cut = context.Render<CodeViewPane>();

        Assert.Equal("unverifiable", cut.Find("[data-pane-content=Code]").GetAttribute("data-source-drift"));
        Assert.Contains("unknown", cut.Find("[data-notice='sourceDrift']").TextContent);
    }

    /// <summary>If the state of the Build Snapshot of a Recording cannot be read, the notice bar says that missing source from that time would go unnoticed (files that can be drawn are drawn).</summary>
    [Fact]
    public void Pane_ShouldSayTheSnapshotStateIsUnknown_WhenItCannotBeRead()
    {
        using var context = CreateContext(out _, out _, rootPath: string.Empty, buildSnapshotDirectory: @"C:\rec\builds\b", snapshotStateUnknown: true);

        var cut = context.Render<CodeViewPane>();

        Assert.NotEmpty(cut.Find("[data-notice='buildSnapshotStateUnknown']").TextContent);
        Assert.NotEmpty(cut.FindAll("[data-line]"));
    }

    /// <summary>With a Build Snapshot, lines are drawn normally (the condition is not the mode but "whether there is something to draw from", so it is the same in Recording).</summary>
    [Fact]
    public void Pane_ShouldDrawLines_WhenTheBuildSnapshotIsBundled()
    {
        using var context = CreateContext(out _, out _, rootPath: string.Empty, buildSnapshotDirectory: @"C:\repo\.rtd\recordings\rec-1\builds\b");

        var cut = context.Render<CodeViewPane>();

        Assert.Empty(cut.FindAll("[data-notice]"));
        Assert.NotEmpty(cut.FindAll("[data-line]"));
        Assert.Equal("snapshot", cut.Find("[data-pane-content=Code]").GetAttribute("data-source-authority"));
    }

    /// <summary>
    /// The reason lines cannot be drawn is stated separately from "Select a file" (nothing selected). The drift bar is needed most when the file is unreadable, so it is shown even without lines.
    /// </summary>
    [Theory]
    [InlineData(SourceFileReadStatus.NotFound, "notFound", "not found")]
    [InlineData(SourceFileReadStatus.Unreadable, "unreadable", "Cannot read")]
    [InlineData(SourceFileReadStatus.Read, "empty", "empty")]
    public void Pane_ShouldSayWhyNoLinesAreDrawn_InsteadOfSelectAFile(SourceFileReadStatus status, string reason, string text)
    {
        var read = status == SourceFileReadStatus.Read ? SourceFileRead.Of([]) : status == SourceFileReadStatus.NotFound ? SourceFileRead.NotFound : SourceFileRead.Unreadable;
        using var context = CreateContext(out _, out _, rootPath: @"C:\repo\src\App", buildSnapshotDirectory: null, drift: SourceDrift.Unreadable, read: read);

        var cut = context.Render<CodeViewPane>();

        Assert.Empty(cut.FindAll("[data-line]"));
        var unavailable = cut.Find("[data-source-unavailable]");
        Assert.Equal(reason, unavailable.GetAttribute("data-source-unavailable"));
        Assert.Contains(text, unavailable.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Select a file", cut.Markup, StringComparison.Ordinal);
        Assert.NotEmpty(cut.Find("[data-notice='sourceDrift']").TextContent);
    }

    /// <summary>
    /// While the focused project is not in the run, the pane says it is waiting, not "nothing selected". This does not depend on whether there is a file index
    /// (there is one after switching the run, and none after starting from a Focus Link). If the name is known, the pane says what has to arrive for it to open.
    /// </summary>
    [Fact]
    public void Pane_ShouldSayItIsWaiting_WhileTheFocusedProjectIsNotInTheRun()
    {
        using var context = CreateContext(out var store, out var focus, rootPath: @"C:\repo\src\App", buildSnapshotDirectory: null);
        var run = store.Runs.Single();
        focus.SelectFile(run.RunId, Guid.NewGuid(), fileIndex: 0);
        focus.NamePlace("src/Gone", "Order.cs");

        var cut = context.Render<CodeViewPane>();

        Assert.Equal("true", cut.Find("[data-place-waiting]").GetAttribute("data-place-waiting"));
        Assert.Contains("src/Gone is not in this run yet. Order.cs opens when it loads.", cut.Markup);

        cut.InvokeAsync(() =>
        {
            focus.SelectRun(run.RunId, Guid.NewGuid(), fileIndex: null);
            focus.NamePlace("src/Gone", "Order.cs");
        });
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-place-waiting]").GetAttribute("data-place-waiting")), UnitTimeouts.Hang);

        cut.InvokeAsync(() => focus.SelectRun(run.RunId, null, null));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-place-waiting]")), UnitTimeouts.Hang);
    }

    /// <summary>
    /// When viewing inside an interval whose value records were discarded by the memory limit, one notice bar states the interval, without a mark per line (values of lines last executed in that interval are empty).
    /// The bar disappears when a view at a tick outside the interval is placed.
    /// </summary>
    [Fact]
    public void Pane_ShouldSayValuesWereDropped_WhenTheTickIsInsideTheDroppedRange()
    {
        using var context = CreateContext(out var store, out _, rootPath: @"C:\repo\src\App", buildSnapshotDirectory: @"C:\repo\.rtd\session\builds\b");
        var project = store.Runs.Single().Projects.Single();
        project.ApplySnapshot(UiProjectStateBuilder.DroppedTraceSnapshot());

        var cut = context.Render<CodeViewPane>();

        Assert.Contains("ticks 1–1", cut.Find("[data-notice='traceUnknownRange']").TextContent);
        Assert.NotEmpty(cut.FindAll("[data-line]"));

        project.ApplySnapshot(UiProjectStateBuilder.HitSnapshot(statementCount: 1));
        Assert.Null(project.TraceUnknownRange);
    }

    /// <summary>If part of a Focus Link could not be opened, the notice bar says so only while at the place right after opening (one-time. It stays when the tick moves, and disappears when the Focus moves).</summary>
    [Fact]
    public void Pane_ShouldSayWhatTheFocusLinkCouldNotOpen_UntilFocusMoves()
    {
        using var context = CreateContext(out _, out var focus, rootPath: @"C:\repo\src\App", buildSnapshotDirectory: @"C:\repo\.rtd\session\builds\b");
        focus.ReportLinkMiss(new FocusLinkMiss(FocusLinkPart.Statement, FocusUrlPolicy.Of(focus)));

        var cut = context.Render<CodeViewPane>();

        Assert.Contains("statement is not in this file", cut.Find("[data-notice='focusLinkUnresolved']").TextContent);

        focus.SelectStatement(0);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-notice='focusLinkUnresolved']")), UnitTimeouts.Hang);
    }

    /// <summary>
    /// When the pin is released in LIVE, the notice bar states the reason and the tick that was pinned, only while at the place where it was released and still at latest (one-time). It disappears when pinned again or when the Focus moves.
    /// </summary>
    [Fact]
    public void Pane_ShouldSayWhyThePinWasReleased_UntilFocusMovesOrPinsAgain()
    {
        using var context = CreateContext(out _, out var focus, rootPath: @"C:\repo\src\App", buildSnapshotDirectory: @"C:\repo\.rtd\session\builds\b");
        focus.SeekTo(120);
        var cut = context.Render<CodeViewPane>();
        Assert.Empty(cut.FindAll("[data-notice='pinReleased']"));

        focus.ReleasePin(FocusPinReleaseReason.WindowPassed);
        cut.WaitForAssertion(() => Assert.Contains("Tick 120 left the live window", cut.Find("[data-notice='pinReleased']").TextContent), UnitTimeouts.Hang);

        focus.SeekTo(130);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-notice='pinReleased']")), UnitTimeouts.Hang);

        focus.ReleasePin(FocusPinReleaseReason.RunEnded);
        cut.WaitForAssertion(() => Assert.Contains("The run ended", cut.Find("[data-notice='pinReleased']").TextContent), UnitTimeouts.Hang);

        focus.SelectStatement(0);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-notice='pinReleased']")), UnitTimeouts.Hang);
    }

    private static BunitContext CreateContext(
        out StubObservationState store,
        out FocusState focus,
        string rootPath,
        string? buildSnapshotDirectory,
        IReadOnlyList<string>? notInSnapshot = null,
        SourceDrift? drift = null,
        bool snapshotStateUnknown = false,
        SourceFileRead? read = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<ISourceFileReader>(new StubSourceFileReader(read ?? SourceFileRead.Of(SourceLines)));
        context.Services.AddSingleton<SourceFileCache>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();

        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();

        var builder = new UiProjectStateBuilder()
            .WithFile("Program.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .WithSource(rootPath, buildSnapshotDirectory)
            .WithSnapshotGaps(notInSnapshot ?? [], snapshotStateUnknown);
        if (drift is { } kind)
        {
            builder.WithDrift("Program.cs", kind);
        }

        var run = builder.Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, fileIndex: 0);
        return context;
    }
}
