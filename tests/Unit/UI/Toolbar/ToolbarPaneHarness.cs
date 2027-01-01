using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Toolbar;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Arrangement;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.Toolbar;

/// <summary>Builds the bUnit context of the toolbar (with a manual clock) and saved / opened Recordings. Each test creates its own context.</summary>
internal static class ToolbarPaneHarness
{
    public static readonly Guid RecordingRunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid RecordingBuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // The "now" of the tests (UTC). If the freeze time is on this day, only the time is shown.
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 12, 30, 0, TimeSpan.Zero);

    public static IRenderedComponent<ToolbarPane> Render(BunitContext context) => context.Render<ToolbarPane>();

    public static RecordingSummary Recording(string id, ulong from, ulong to) =>
        new(id, DateTimeOffset.UnixEpoch, null, [new RecordingRunSummary(RecordingRunId, 1, "App.exe", DateTimeOffset.UnixEpoch, null, [Project("src/App", from, to)], [], [])]);

    public static OpenedRecordingState Opened(RecordingSummary summary)
    {
        var run = new RunState(RecordingRunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(RecordingBuildId, () => new RunProjectState(RecordingBuildId, "App", InstrumentationMapFactory.Map(buildId: RecordingBuildId, files: [InstrumentationMapFactory.File("A.cs")]), ProjectSourceSnapshot.Unknown));
        return new OpenedRecordingState(summary, [run], new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>>(), new StubRecordingHistorySource());
    }

    public static BunitContext CreateContext(out StubDebuggerRequests requests, out FocusState focus, out StubObservationState store)
    {
        var context = new BunitContext();
        // The key shortcuts (ShortcutKeys) and the quick jump list (VirtualizedList) go to load JS modules. bUnit does not run JS, so they are let through.
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<PaneArrangementState>();
        // The capture list requests through the same place as the menus of the panes.
        context.Services.AddSingleton<RealtimeDebugger.UI.Operations.ObjectOperations>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.Problems.RequestProblems>();
        // The clock that decides the few seconds of "saved" and whether the freeze time is today (local is fixed to UTC).
        context.Services.AddSingleton<TimeProvider>(new ManualTimeProvider(Now, TimeZoneInfo.Utc));
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        requests = (StubDebuggerRequests)context.Services.GetRequiredService<IDebuggerRequests>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }

    private static RecordingProjectSummary Project(string key, ulong from, ulong to) => new(key.Split('/')[^1], key, RecordingBuildId, from, to, BuildSnapshotSource.Complete, BuildSnapshotReason: null);
}
