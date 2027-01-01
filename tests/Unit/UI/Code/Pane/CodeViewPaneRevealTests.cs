using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Tests.Unit.Support;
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
/// Code brings the focused place into view (the wiring of Focus → pane → scrolling of the list). JS does not run, so the line requested of the list is checked.
/// </summary>
public sealed class CodeViewPaneRevealTests
{
    private const string ListModulePath = "./_content/RealtimeDebugger.UI/Components/Shared/VirtualizedList.razor.js";

    private static readonly IReadOnlyList<string> SourceLines = ["void M0()", "{", "}", "void M1()", "{", "    n++;", "}"];

    /// <summary>Also when the Focus exists before the pane (opened with a Focus Link), the statement is brought into view.</summary>
    [Fact]
    public void Pane_ShouldRevealFocusedStatement_WhenFocusWasSetBeforeThePaneStarted()
    {
        using var context = CreateContext(out var store, out var focus, out var module);
        var run = BuildRun();
        store.Add(run);
        focus.JumpToStatement(run.RunId, run.Projects.Single().BuildId, fileIndex: 0, statementId: 2);

        var cut = context.Render<CodeViewPane>();

        cut.WaitForAssertion(() => Assert.Equal([5], RevealedRows(module)), UnitTimeouts.Hang);
    }

    /// <summary>When the focused method exists before the pane, the first line of the method is brought into view.</summary>
    [Fact]
    public void Pane_ShouldRevealFocusedMethod_WhenFocusWasSetBeforeThePaneStarted()
    {
        using var context = CreateContext(out var store, out var focus, out var module);
        var run = BuildRun();
        store.Add(run);
        focus.SelectMethod(run.RunId, run.Projects.Single().BuildId, fileIndex: 0, methodIndex: 1);

        var cut = context.Render<CodeViewPane>();

        cut.WaitForAssertion(() => Assert.Equal([3], RevealedRows(module)), UnitTimeouts.Hang);
    }

    /// <summary>While the focused run does not exist yet (the registration comes later), nothing is brought into view; it is done once the lines can be drawn (the request is not discarded).</summary>
    [Fact]
    public void Pane_ShouldRevealFocusedStatement_WhenItsRunArrivesAfterTheFocus()
    {
        using var context = CreateContext(out var store, out var focus, out var module);
        var run = BuildRun();
        focus.JumpToStatement(run.RunId, run.Projects.Single().BuildId, fileIndex: 0, statementId: 2);
        var cut = context.Render<CodeViewPane>();
        Assert.Empty(RevealedRows(module));

        store.Add(run);
        store.Raise(new ObservationChange(ObservationChangeKind.RunRegistered, run.RunId));

        cut.WaitForAssertion(() => Assert.Equal([5], RevealedRows(module)), UnitTimeouts.Hang);
    }

    /// <summary>A statement selected by a click in the pane itself is not brought into view (the position the person is looking at does not move).</summary>
    [Fact]
    public void Pane_ShouldNotReveal_WhenStatementIsSelectedByClickingTheCode()
    {
        using var context = CreateContext(out var store, out var focus, out var module);
        var run = BuildRun();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, fileIndex: 0);
        var cut = context.Render<CodeViewPane>();

        cut.Find("[data-stmt-id='2']").Click();

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-stmt-id='2']").GetAttribute("data-selected")), UnitTimeouts.Hang);
        Assert.Empty(RevealedRows(module));
    }

    // The lines requested of the list (0-based). The arguments are, in order, the list element, the line, and the line height.
    private static List<int> RevealedRows(BunitJSModuleInterop module) =>
        module.Invocations["scrollIntoView"].Select(invocation => Convert.ToInt32(invocation.Arguments[1])).ToList();

    /// <summary>M0 has a statement on line 1, and M1 has statements on line 4 (declaration) and line 6 (body).</summary>
    private static RunState BuildRun() => new UiProjectStateBuilder()
        .WithFile("Program.cs")
        .WithMethod(fileIndex: 0, "M0", statementId: 0)
        .WithMethod(fileIndex: 0, "M1", statementId: 1)
        .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, methodIndex: 0)
        .WithStatement(fileIndex: 0, startLine: 4, endLine: 4, methodIndex: 1)
        .WithStatement(fileIndex: 0, startLine: 6, endLine: 6, methodIndex: 1)
        .Build();

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus, out BunitJSModuleInterop module)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        module = context.JSInterop.SetupModule(ListModulePath);
        module.Mode = JSRuntimeMode.Loose;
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

        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }
}
