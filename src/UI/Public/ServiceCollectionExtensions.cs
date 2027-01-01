using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RealtimeDebugger.UI.Components.Layout;
using RealtimeDebugger.UI.Eventing;
using RealtimeDebugger.UI.Requests;
using RealtimeDebugger.UI.State.Arrangement;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.UI.Public;

/// <summary>DI registration of the Debugger UI. Both the host and the tests call this one.</summary>
public static class ServiceCollectionExtensions
{
    /// <remarks>
    /// The host registers environment-dependent implementations (<see cref="ISourceFileReader"/> etc.). The RCL does not know the file system.
    /// The Observation State Store requires <c>DebuggerHost</c>, so use this together with <c>AddRealtimeDebugger</c>.
    /// </remarks>
    public static IServiceCollection AddDebuggerUi(this IServiceCollection services)
    {
        services.AddSingleton<IUiText, EnglishUiText>();

        // The Observation State Store is logically one, and is actually 2 tiers: the shared part (copy of the facts common to everyone; one per process; does not fetch observation data twice) and
        // the part per Viewpoint (circuit) (snapshots and leases of the Opened Recording). IObservationState, which panes see, is bound to the per-Viewpoint instance.
        services.AddSingleton<SharedObservationState>();
        services.AddSingleton<ISharedObservationState>(provider => provider.GetRequiredService<SharedObservationState>());
        services.AddScoped<ObservationStateStore>();
        services.AddScoped<IObservationState>(provider => provider.GetRequiredService<ObservationStateStore>());
        services.AddSingleton<SourceFileCache>();

        // Where panes run work that must not hold the renderer, and the clock that paces it. The host usually registers the clock already.
        services.AddSingleton<IBackgroundRunner, ThreadPoolBackgroundRunner>();
        services.TryAddSingleton(TimeProvider.System);

        // The exit for requests (Command + configuration edits). It only relays to DebuggerHost in one line, so its lifetime is singleton, the same as the host.
        services.AddSingleton<IDebuggerRequests, DebuggerRequestAdapter>();

        // One Focus per Viewpoint (circuit). The host creates the scope (ui-internals.md「マルチウィンドウへの拡張方針」).
        services.AddScoped<FocusState>();

        // Object Operations (menus, execution, popover) are also one per Viewpoint.
        services.AddScoped<Operations.ObjectOperations>();

        // Failed requests (per pane) and the view options are also one per Viewpoint.
        services.AddScoped<RequestProblems>();
        services.AddScoped<State.View.ViewOptions>();

        // The selected arrangement is also one per Viewpoint.
        services.AddScoped<PaneArrangementState>();

        // The mapping between slots and panes is the same in every window and every arrangement (immutable data). What differs per window is the arrangement, which the Layout chooses.
        services.AddSingleton(_ => BuiltInPaneCatalog.Create());

        return services;
    }
}
