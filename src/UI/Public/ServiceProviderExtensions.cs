using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Public;

/// <summary>Startup of the Debugger UI.</summary>
public static class ServiceProviderExtensions
{
    /// <summary>Starts subscribing to observation.</summary>
    /// <remarks>
    /// <para>
    /// <b>The host must call this before the observation server starts listening.</b> If the subscription is done first, later debuggees
    /// arrive in the guaranteed order "connection event → tick" (because the receive loop of one connection does not read the next message
    /// until the registration handler completes). If called after listening starts, the connection event of a debuggee that connected in the gap
    /// is missed, and a tick becomes known before its registration.
    /// </para>
    /// <para>
    /// If the call is forgotten, the subscription does not start until the screen is first drawn, and the ticks until then are missed.
    /// If the order is wrong, <c>SharedObservationState</c> reconciles the reversal with a provisional run, so
    /// the display does not break, but the host must call in the correct order.
    /// </para>
    /// </remarks>
    public static void ActivateDebuggerUi(this IServiceProvider services) =>
        services.GetRequiredService<SharedObservationState>();

}
