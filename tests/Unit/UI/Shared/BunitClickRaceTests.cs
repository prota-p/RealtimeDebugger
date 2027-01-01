using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Bunit.Rendering;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Components.StatusBar;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.Tests.Unit.UI.Shared;

/// <summary>
/// Clicks while a pane is being redrawn by notifications from the observation thread (unit tests). Reproduces the missed clicks of the integration tests without a real debuggee, and
/// locks in the property "if redrawn between finding and clicking, the click does not reach the handler" and the practice that avoids it.
/// </summary>
public sealed class BunitClickRaceTests
{
    private static readonly IReadOnlyList<string> SourceLines = ["a();", "b(); c();", "d();"];

    /// <summary>Blazor event attributes appear in bUnit's markup as handler ids (this name is used to check whether the id is the same).</summary>
    private const string HandlerIdAttribute = "blazor:onclick";

    /// <summary>The interval at which ticks are sent (not a wait but the pace of the input). An order of magnitude denser than the 10 Hz of a real debuggee, to make races between clicks and redraws more likely.</summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(2);

    /// <summary>
    /// For a handler whose lambda captures a loop variable (Code segments), the delegate instance changes on every redraw, so
    /// the handler id is reassigned. The old id is discarded in that batch.
    /// </summary>
    [Fact]
    public void EventHandlerId_ShouldBeReassigned_OnRepaint_WhenTheHandlerCapturesALoopVariable()
    {
        using var context = CreateContext(out _, out var store, out var run);
        var cut = context.Render<CodeViewPane>();

        var before = cut.Find("[data-stmt-id='2']").GetAttribute(HandlerIdAttribute);
        Assert.NotNull(before);

        Tick(store, run, tickSeq: 101);
        cut.WaitForAssertion(() => Assert.Equal("9", cut.Find("[data-stmt-id='2']").GetAttribute("data-intensity")), UnitTimeouts.Hang);

        Assert.NotEqual(before, cut.Find("[data-stmt-id='2']").GetAttribute(HandlerIdAttribute));
    }

    /// <summary>
    /// Conversely, for a method group handler that captures no loop variable (status bar buttons), the delegates are equal across redraws, and
    /// the handler id is kept. This difference is why how easily clicks are missed differs per pane.
    /// </summary>
    [Fact]
    public void EventHandlerId_ShouldSurviveRepaint_WhenTheHandlerIsAMethodGroup()
    {
        using var context = new BunitContext();
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        var store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        var run = new UiProjectStateBuilder().WithFile("Worker.cs").WithStatement(fileIndex: 0, startLine: 1, endLine: 1).Build();
        store.Add(run);

        var cut = context.Render<StatusBarPane>();
        var before = cut.Find("[data-status=held]").GetAttribute(HandlerIdAttribute);
        Assert.NotNull(before);

        run.AdvanceTick(run.TickSeq + 1, DateTimeOffset.UnixEpoch);
        run.Projects.Single().ApplyHeld(new Dictionary<int, HeldStatement> { [0] = new(0, [new HeldThread(1, 0, DateTimeOffset.UnixEpoch, LimitMs: null, StartSeq: 1)], DateTimeOffset.UnixEpoch) });
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, run.RunId));
        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find("[data-pane-content=Status]").GetAttribute("data-held-infinite")), UnitTimeouts.Hang);

        Assert.Equal(before, cut.Find("[data-status=held]").GetAttribute(HandlerIdAttribute));
    }

    /// <summary>After a redraw, the element as of when it was found still points to the old id, and the click does not reach the handler (bUnit throws for an unknown id).</summary>
    [Fact]
    public void Click_ShouldNotReachTheHandler_WhenTheElementWasFoundBeforeARepaint()
    {
        using var context = CreateContext(out var focus, out var store, out var run);
        var cut = context.Render<CodeViewPane>();

        // The form that chooses from a list (FindAll) returns the elements as is, so even after a redraw they point to the ids as of when they were found.
        var segment = cut.FindAll("[data-stmt-id='2']").Single();

        Tick(store, run, tickSeq: 101);
        cut.WaitForAssertion(() => Assert.Equal("9", cut.Find("[data-stmt-id='2']").GetAttribute("data-intensity")), UnitTimeouts.Hang);

        Assert.Throws<UnknownEventHandlerIdException>(() => segment.Click());
        Assert.Null(focus.StatementId);
    }

    /// <summary>Even while notifications keep coming, finding and clicking within one cycle of the renderer reaches the handler every time.</summary>
    [Fact]
    public async Task Click_ShouldAlwaysReachTheHandler_WhileTicksRepaintThePane()
    {
        using var context = CreateContext(out var focus, out var store, out var run);
        var cut = context.Render<CodeViewPane>();

        using var pump = new CancellationTokenSource();
        var ticking = Ticking(store, run, pump.Token);
        try
        {
            for (var i = 0; i < 100; i++)
            {
                var statementId = 1 + (i % 2);
                await BunitClicks.ClickAsync(cut, $"[data-stmt-id='{statementId}']");
                Assert.Equal(statementId, focus.StatementId);
            }
        }
        finally
        {
            await pump.CancelAsync();
            await ticking;
        }
    }

    /// <summary>Keeps sending ticks in place of the observation thread (denser than the 10 Hz of a real debuggee, to make races more likely).</summary>
    private static async Task Ticking(StubObservationState store, RunState run, CancellationToken ct)
    {
        await Task.Yield();
        var tickSeq = run.TickSeq;
        while (!ct.IsCancellationRequested)
        {
            Tick(store, run, ++tickSeq);
            try
            {
                await Task.Delay(TickInterval, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Advances one tick. Hits are every 5 ticks, so the intensity changes every tick and the line is always redrawn.</summary>
    private static void Tick(StubObservationState store, RunState run, ulong tickSeq)
    {
        var project = run.Projects.Single();
        var lastHit = tickSeq - (tickSeq % 5);
        project.RecordStatementHit(0, lastHit);
        project.RecordStatementHit(1, lastHit);
        project.RecordStatementHit(2, lastHit);
        run.AdvanceTick(tickSeq, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100));
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, run.RunId));
    }

    private static BunitContext CreateContext(out FocusState focus, out StubObservationState store, out RunState run)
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

        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();

        run = new UiProjectStateBuilder()
            .WithFile("Program.cs")
            .WithStatement(0, startLine: 1, endLine: 1)
            .WithStatement(0, startLine: 2, endLine: 2, startColumn: 1, endColumn: 5)
            .WithStatement(0, startLine: 2, endLine: 2, startColumn: 6, endColumn: 10)
            .WithStatementHitAt(0, 100)
            .WithStatementHitAt(1, 100)
            .WithStatementHitAt(2, 100)
            .Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, fileIndex: 0);
        return context;
    }
}
