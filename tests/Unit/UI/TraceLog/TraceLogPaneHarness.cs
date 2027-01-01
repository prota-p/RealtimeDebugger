using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.UI.Eventing;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;
using RealtimeDebugger.UI.State.View;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>Builds the bUnit context of the Trace Log pane, a run, and trace windows by hand. Each test creates its own context.</summary>
internal static class TraceLogPaneHarness
{
    public static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>A run of 1 project with 2 files (Worker.cs: #0 / Other.cs: #1). The tick has advanced to 101.</summary>
    public static RunState Run()
    {
        var run = new RunState(RunId, new RunSummary(4242, "App.exe", "DEV-01", "App", string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", Map(), ProjectSourceSnapshot.Unknown));
        run.AdvanceTick(101, DateTimeOffset.UnixEpoch.AddSeconds(10));
        return run;
    }

    public static ProjectInstrumentationMap Map() =>
        InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectStableKey: "src/App",
            files: [InstrumentationMapFactory.File("Worker.cs"), InstrumentationMapFactory.File("Other.cs")],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, startLine: 4), InstrumentationMapFactory.Statement(fileId: 1, startLine: 8)]);

    public static TraceTickHistory History(List<TraceTickRecord> records) => History(records, 1, 101);

    public static TraceTickHistory History(List<TraceTickRecord> records, ulong fromTickSeq, ulong toTickSeq) =>
        new(fromTickSeq, toTickSeq, [.. records], retainedFromTickSeq: 0, latestObservedTickSeq: toTickSeq);

    public static TraceTickRecord Record(ulong tickSeq, params TraceHitEntry[] hits) =>
        new(tickSeq, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100), TraceEventNumbering.Numbered(tickSeq, hits), []);

    public static TraceHitEntry Hit(int statementId, long node = 0) =>
        new(BuildId, statementId, ThreadId: 1, DateTimeOffset.UnixEpoch, [new VariableNode("x", "System.Int32", "1", VariableKind.Primitive, [])], node);

    /// <param name="runner">Where the tree is built. Null builds it in place, so a test reads the rows right after an operation.</param>
    /// <param name="time">The clock of the pane. Null is one that does not move (no pacing wait).</param>
    public static BunitContext CreateContext(out StubObservationState store, out FocusState focus, IBackgroundRunner? runner = null, TimeProvider? time = null)
    {
        var context = new BunitContext();
        // Scrolling to follow the end exists only in a browser. A no-op is fine in bUnit (the effect is checked in real-environment tests).
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<ViewOptions>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton(runner ?? new InlineBackgroundRunner());
        context.Services.AddSingleton(time ?? new ManualTimeProvider());
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }
}
