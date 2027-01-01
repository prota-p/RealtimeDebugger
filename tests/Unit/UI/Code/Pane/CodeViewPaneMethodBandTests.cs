using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.Tests.Unit.UI.Code.Pane;

/// <summary>
/// The band that shows where in Code the focused method is (the wiring of Focus → pane).
/// The landing point cannot be read from scrolling alone, so the range is exposed in the DOM.
/// </summary>
public sealed class CodeViewPaneMethodBandTests
{
    private static readonly IReadOnlyList<string> SourceLines = ["void M0()", "{", "}", "void M1()", "{", "    n++;", "}"];

    /// <summary>When a method is selected in Methods, the band appears on the lines of its range (the first line and the body are distinguished).</summary>
    [Fact]
    public void Pane_ShouldBandFocusedMethod_WhenMethodIsSelected()
    {
        using var context = CreateContext(out var run, out var focus);
        var project = run.Projects.Single();
        focus.SelectMethod(run.RunId, project.BuildId, fileIndex: 0, methodIndex: 1);

        var cut = context.Render<CodeViewPane>();

        Assert.Equal(
            [null, null, null, "start", "body", "body", null],
            cut.FindAll("[data-line]").Select(line => line.GetAttribute("data-method-selected")));
    }

    /// <summary>Also after a jump to a statement (the method of the Focus has been dropped), the band appears on the method the statement belongs to.</summary>
    [Fact]
    public void Pane_ShouldBandFocusedMethod_WhenOnlyAStatementIsFocused()
    {
        using var context = CreateContext(out var run, out var focus);
        var project = run.Projects.Single();
        focus.JumpToStatement(run.RunId, project.BuildId, fileIndex: 0, statementId: 1);

        var cut = context.Render<CodeViewPane>();

        Assert.Null(focus.MethodIndex);
        Assert.Equal(
            [null, null, null, "start", "body", "body", null],
            cut.FindAll("[data-line]").Select(line => line.GetAttribute("data-method-selected")));
    }

    /// <summary>When only a file is selected, the band does not appear (there is no focused method).</summary>
    [Fact]
    public void Pane_ShouldNotBand_WhenOnlyTheFileIsFocused()
    {
        using var context = CreateContext(out var run, out var focus);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, fileIndex: 0);

        var cut = context.Render<CodeViewPane>();

        Assert.All(cut.FindAll("[data-line]"), line => Assert.Null(line.GetAttribute("data-method-selected")));
    }

    /// <summary>M0 has a statement on line 1, and M1 has statements on line 4 (declaration) and line 6 (body).</summary>
    private static BunitContext CreateContext(out RunState run, out FocusState focus)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<ISourceFileReader>(new StubSourceFileReader(SourceLines));
        context.Services.AddSingleton<SourceFileCache>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();

        var store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();

        run = new UiProjectStateBuilder()
            .WithFile("Program.cs")
            .WithMethod(fileIndex: 0, "M0", statementId: 0)
            .WithMethod(fileIndex: 0, "M1", statementId: 1)
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, methodIndex: 0)
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4, methodIndex: 1)
            .WithStatement(fileIndex: 0, startLine: 6, endLine: 6, methodIndex: 1)
            .Build();
        store.Add(run);
        return context;
    }
}
