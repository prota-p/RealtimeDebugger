using Microsoft.Extensions.Logging;

namespace RealtimeDebugger.Observation.Application.Eventing;

/// <summary>Shared helper that turns exceptions of subscriber callbacks into warning logs, protecting the internal state and the receive loop of the raiser.</summary>
internal static class SafeEventRaiser
{
    public static void Raise(ILogger log, Action invoke, string failureLogTemplate, params object?[] failureLogArgs)
    {
        try
        {
            invoke();
        }
#pragma warning disable RTD1801 // Isolates failures of subscribers. The subscriber itself leaves the mark of a loss
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            log.LogWarning(ex, failureLogTemplate, failureLogArgs);
        }
    }
}
