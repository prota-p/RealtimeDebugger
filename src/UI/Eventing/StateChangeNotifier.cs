using Microsoft.Extensions.Logging;

namespace RealtimeDebugger.UI.Eventing;

/// <summary>
/// Delivers state change notifications, isolating each subscriber.
/// </summary>
/// <remarks>
/// <para>
/// A plain <c>Changed?.Invoke()</c> only calls the multicast delegate once, so if one subscriber throws,
/// **the notification does not reach the later subscribers**. In the UI this becomes silence per pane (the render failure of one pane leaves
/// the remaining panes not updated). This calls subscribers one at a time, turns a failure into a warning log, and moves on.
/// </para>
/// <para>
/// <c>SafeEventRaiser</c> in Observation looks the same but protects something different. It protects the **raiser** (the receive loop,
/// internal state) from subscriber exceptions and does not isolate subscribers from each other. The UI needs the latter, so
/// instead of sharing a helper that is not on the public surface, one with the needed semantics is placed on the UI side.
/// </para>
/// </remarks>
internal static class StateChangeNotifier
{
    public static void Notify(ILogger log, Action? changed, string failureLogTemplate, params object?[] failureLogArgs)
    {
        if (changed is null)
        {
            return;
        }

        foreach (var subscriber in changed.GetInvocationList())
        {
            try
            {
                ((Action)subscriber)();
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, failureLogTemplate, failureLogArgs);
            }
        }
    }

    /// <summary>Notification that carries "what changed". The isolation semantics are the same as in the version without an argument.</summary>
    public static void Notify<T>(ILogger log, Action<T>? changed, T argument, string failureLogTemplate, params object?[] failureLogArgs)
    {
        if (changed is null)
        {
            return;
        }

        foreach (var subscriber in changed.GetInvocationList())
        {
            try
            {
                ((Action<T>)subscriber)(argument);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, failureLogTemplate, failureLogArgs);
            }
        }
    }
}
