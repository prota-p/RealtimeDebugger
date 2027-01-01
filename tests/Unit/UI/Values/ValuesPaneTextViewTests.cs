using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.Values;

/// <summary>`View text…` of a string value row: shows the full text in a dialog with a backdrop (3 cases: not cut, cut and readable, cut and not readable).</summary>
public sealed class ValuesPaneTextViewTests
{
    private static readonly string CutSummary = new string('x', 256) + "…";

    /// <summary>A value that is not cut shows the text it holds and the character count without reading. The menu of a value that is not a string has no `View text…`. Esc closes it.</summary>
    [Fact]
    public void ShortText_ShouldShowTheHeldTextWithoutReading()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find("[data-var-expr='count'] > [data-row-action=more]").Click();
        Assert.Empty(surface.FindAll("[data-operation=viewText]"));
        surface.Find(".popover-catcher").Click();

        cut.Find("[data-var-expr='name'] > [data-row-action=more]").Click();
        Assert.Equal(["viewText", "addValueToWatch", "copyValue", "copyValueExpression"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find("[data-operation=viewText]").Click();

        var dialog = surface.Find("[data-text-view]");
        Assert.Equal("false", dialog.GetAttribute("data-text-view-cut"));
        Assert.Null(dialog.GetAttribute("data-text-view-read"));
        Assert.Equal("line 1\nline 2", surface.Find("[data-text-view-text]").TextContent);
        Assert.Equal("13", surface.Find("[data-text-view-length]").GetAttribute("data-text-view-length"));
        Assert.Equal("name", surface.Find("[data-text-view-expression]").TextContent);
        Assert.Empty(commands.Calls);

        surface.Find("[role=dialog]").KeyDown("Escape");
        Assert.Empty(surface.FindAll("[data-text-view]"));
    }

    /// <summary>
    /// A value that is cut and can be read now is read after opening, with `chars` 65,536 (copies neither members nor elements), and is replaced by the read text and the mark and time of values read now.
    /// If it is cut even at the limit, says that it is cut (the original length is a field of the response).
    /// </summary>
    [Fact]
    public void CutText_ShouldReadTheFullTextWhenTheRunIsAlive()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        var pending = StubDebuggerRequests.Pending();
        commands.Handler = _ => pending.Task;
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find("[data-var-expr='note'] > [data-row-action=more]").Click();
        surface.Find("[data-operation=viewText]").Click();

        var call = Assert.Single(commands.Calls);
        Assert.Equal(("note", new TraceValueExtent(Depth: 0, Elements: 0, Chars: TraceValueExtent.MaxChars)), (call.Expression, call.Extent));
        surface.WaitForAssertion(() => Assert.Equal("pending", surface.Find("[data-text-view]").GetAttribute("data-text-view-read")), UnitTimeouts.Hang);
        Assert.Equal(256, surface.Find("[data-text-view-text]").TextContent.Length);

        var full = new string('y', TraceValueExtent.MaxChars) + "…";
        pending.SetResult(new InspectResponse("r", call.RunId, call.BuildId, null, call.StatementId, call.Expression, InspectResponseStatus.Success, null, string.Empty,
            new VariableNode("note", "System.String", full, VariableKind.String, [], OriginalLength: 120_000)));

        surface.WaitForAssertion(
            () =>
            {
                var dialog = surface.Find("[data-text-view]");
                Assert.Equal(("read", "true"), (dialog.GetAttribute("data-text-view-read"), dialog.GetAttribute("data-text-view-cut")));
                Assert.Equal(TraceValueExtent.MaxChars, surface.Find("[data-text-view-text]").TextContent.Length);
                Assert.Contains("120,000", surface.Find("[data-text-view-length]").TextContent);
                Assert.Equal("read", surface.Find("[data-text-view-read-at] [data-mark]").GetAttribute("data-mark"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>A value that is cut and cannot be read now (the run has ended) shows the text it holds without reading, and says that it is cut and cannot be read.</summary>
    [Fact]
    public void CutText_ShouldSayItCannotBeReadWhenTheRunHasEnded()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus).MarkTerminated();
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find("[data-var-expr='note'] > [data-row-action=more]").Click();
        surface.Find("[data-operation=viewText]").Click();

        var dialog = surface.Find("[data-text-view]");
        Assert.Equal("true", dialog.GetAttribute("data-text-view-cut"));
        Assert.Null(dialog.GetAttribute("data-text-view-read"));
        Assert.Equal(new string('x', 256), surface.Find("[data-text-view-text]").TextContent);
        Assert.NotEmpty(surface.FindAll("[data-text-view-note]"));
        Assert.Empty(commands.Calls);
    }

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus, out StubDebuggerRequests commands)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton(TimeProvider.System);
        context.Services.AddSingleton<RealtimeDebugger.UI.Operations.ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        commands = (StubDebuggerRequests)context.Services.GetRequiredService<IDebuggerRequests>();
        return context;
    }

    /// <summary>Statement 0 has recorded values (`name` = a short string, `note` = a string cut at 256 characters, `count` = a number). The Focus is on statement 0.</summary>
    private static RunState RecordedRun(StubObservationState store, FocusState focus)
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(statementId: 0))
            .WithLatestValue(
                0,
                new VariableNode("name", "System.String", "line 1\nline 2", VariableKind.String, []),
                new VariableNode("note", "System.String", CutSummary, VariableKind.String, []),
                new VariableNode("count", "System.Int32", "3", VariableKind.Primitive, []))
            .Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, fileIndex: 0);
        focus.SelectStatement(0);
        return run;
    }
}
