using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Components.Methods;
using RealtimeDebugger.UI.Components.Scope;
using RealtimeDebugger.UI.Components.Shared;
using RealtimeDebugger.UI.Components.TraceLog;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.Shared;

/// <summary>
/// Even when strings that come from the debuggee (values, type names, variable names, source lines, file and method names, run names, Notice text) contain HTML,
/// they appear as text, not as elements. How the code is written (the allowlist of places that insert HTML) is checked by the governance rule <c>Arch.Security.HtmlSinksAreConfined</c>.
/// </summary>
[Trait("Threat", "value-rendering")]
public sealed class ValueRenderingTests
{
    private const string Hostile = "<img src=x onerror=alert(1)><script>alert(1)</script>";

    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void TraceLogRow_ShouldRenderHostileValuesAndLocation_AsText()
    {
        using var context = new BunitContext();
        var location = new TraceLogLocation(RunId, BuildId, Hostile, 12, 0, Hostile, 10, Hostile, 100);
        var hit = new TraceLogHit(new TraceLogHitKey(BuildId, 100, 0), 7, [HostileNode()], IsExpanded: false) { ExpressionCount = 1 };

        var cut = context.Render<TraceLogRowView>(parameters => parameters
            .Add(p => p.Row, new TraceLogRow(TraceLogRowKind.Hit, 100, DateTimeOffset.UnixEpoch, location, hit, null, null, null)));

        AssertRenderedAsText(cut, ".trace-value");
    }

    [Fact]
    public void ValuesPane_ShouldRenderHostileNameTypeAndSummary_AsText()
    {
        using var context = new BunitContext();
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton(TimeProvider.System);
        context.Services.AddSingleton<RealtimeDebugger.UI.Operations.ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();
        var store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        var focus = context.Services.GetRequiredService<FocusState>();
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .WithLatestValue(0, HostileNode())
            .Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, fileIndex: 0);
        var cut = context.Render<ValuesPane>();

        focus.SelectStatement(0);

        cut.WaitForAssertion(() => AssertRenderedAsText(cut, ".var-summary"), UnitTimeouts.Hang);
    }

    [Fact]
    public void CodeLine_ShouldRenderHostileSourceTextAndInlineValues_AsText()
    {
        using var context = new BunitContext();
        var line = new CodeLine(
            1,
            [new CodeSegment([new CodeToken(Hostile)], [0], 0, false)],
            0,
            InlineValues: [new InlineValueGroup(0, [new InlineValue(Hostile, Hostile, Hostile, Hostile)], IsTruncated: false, Hostile, TickSeq: 1, HitAt: DateTimeOffset.UnixEpoch)],
            HasStatementStart: true);

        var cut = context.Render<CodeLineView>(parameters => parameters.Add(p => p.Line, line));

        AssertRenderedAsText(cut, ".code-line-text");
        AssertRenderedAsText(cut, ".inline-group");
    }

    [Fact]
    public void ScopeRow_ShouldRenderHostileLabel_AsText()
    {
        using var context = new BunitContext();
        var row = new ScopeRow(
            new ScopeNode(ScopeNodeKey.File(RunId, BuildId, 3), Depth: 2, Hostile, HasChildren: false, IsExpanded: false),
            HeatSummary.Cold, IsRunning: true, IsSelected: false);

        var cut = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, row)
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.OnSelect, _ => { }));

        AssertRenderedAsText(cut, "[data-scope-kind]");
    }

    [Fact]
    public void MethodRow_ShouldRenderHostileName_AsText()
    {
        using var context = new BunitContext();

        var cut = context.Render<MethodRowView>(parameters => parameters
            .Add(p => p.Row, new MethodRow(0, Hostile, Hostile, HeatSummary.Cold, IsSelected: false))
            .Add(p => p.OnSelect, _ => { }));

        AssertRenderedAsText(cut, "*");
    }

    [Fact]
    public void RunRow_ShouldRenderHostileRunName_AsText()
    {
        using var context = new BunitContext();
        var row = new ScopeRow(
            new ScopeNode(ScopeNodeKey.Run(RunId), Depth: 0, Hostile, HasChildren: true, IsExpanded: false),
            HeatSummary.Cold, IsRunning: true, IsSelected: false, IsFocused: true);

        var cut = context.Render<ScopeRowView>(parameters => parameters
            .Add(p => p.Row, row)
            .Add(p => p.TerminatedLabel, "terminated")
            .Add(p => p.OnSelect, _ => { }));

        AssertRenderedAsText(cut, "[data-scope-kind]");
    }

    [Fact]
    public void NoticeBar_ShouldRenderHostileTextAndTitle_AsText()
    {
        using var context = new BunitContext();

        var cut = context.Render<NoticeBar>(parameters => parameters
            .Add(p => p.Kind, "registrationRejected")
            .Add(p => p.Text, Hostile)
            .Add(p => p.Title, Hostile));

        AssertRenderedAsText(cut, ".notice-bar-text");
        Assert.Equal(Hostile, cut.Find(".notice-bar").GetAttribute("title"));
    }

    private static VariableNode HostileNode() => new(Hostile, Hostile, Hostile, VariableKind.String, []);

    /// <summary>The HTML string does not become elements (img, script) but appears as the text of an element of <paramref name="textSelector"/>.</summary>
    private static void AssertRenderedAsText<TComponent>(IRenderedComponent<TComponent> cut, string textSelector)
        where TComponent : Microsoft.AspNetCore.Components.IComponent
    {
        Assert.Empty(cut.FindAll("img, script"));
        Assert.Contains(cut.FindAll(textSelector), element => element.TextContent.Contains(Hostile, StringComparison.Ordinal));
    }
}
