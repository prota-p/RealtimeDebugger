using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.Timeline;

/// <summary>Builds the bUnit context of the timeline pane, an opened Recording, and activity windows by hand. Each test creates its own context.</summary>
internal static class TimelinePaneHarness
{
    public const string RecordingId = "2026-09-09_120000";
    public static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static BunitContext CreateContext(out StubObservationState store, out FocusState focus) =>
        CreateContext(out store, out focus, out _);

    public static BunitContext CreateContext(out StubObservationState store, out FocusState focus, out StubDebuggerRequests requests)
    {
        var context = new BunitContext();
        // The container (TimelineViewport) goes to load a JS module. bUnit does not run JS, so it is let through.
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        requests = (StubDebuggerRequests)context.Services.GetRequiredService<IDebuggerRequests>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }

    public static ProjectInstrumentationMap Map() =>
        InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectStableKey: "src/App",
            files: [InstrumentationMapFactory.File("Worker.cs")],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, startLine: 4), InstrumentationMapFactory.Statement(fileId: 0, startLine: 8)]);

    /// <summary>The opened state of a Recording with the same project (recorded range <c>[from, to]</c>), and the stub that supplies its history.</summary>
    public static (OpenedRecordingState Opened, StubRecordingHistorySource Source) OpenedRecording(ulong from, ulong to)
    {
        var run = new RunState(RunId, new RunSummary(4242, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.MarkTerminated();
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", Map(), ProjectSourceSnapshot.Unknown));
        var source = new StubRecordingHistorySource();
        return (new OpenedRecordingState(Recording(from, to), [run], new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>>(), source), source);
    }

    public static RecordingSummary Recording(ulong fromTickSeq, ulong toTickSeq) =>
        new(
            RecordingId,
            DateTimeOffset.UnixEpoch,
            null,
            [new RecordingRunSummary(RunId, 4242, "App.exe", DateTimeOffset.UnixEpoch, null, [new RecordingProjectSummary("App", "src/App", BuildId, fromTickSeq, toTickSeq, BuildSnapshotSource.Complete, BuildSnapshotReason: null)], [], [])]);

    public static ActivityTickHistory Activity(ulong from, ulong to, ulong retainedFrom, params ActivityDiff[] diffs) =>
        new(from, to, diffs, retainedFrom, latestObservedTickSeq: to);

    public static ActivityDiff Diff(ulong tickSeq, int executedBits) =>
        new(tickSeq, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100), [executedBits]);
}
