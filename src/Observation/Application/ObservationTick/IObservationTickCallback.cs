using RealtimeDebugger.Observation.Public.ObservationTick;

namespace RealtimeDebugger.Observation.Application.ObservationTick;

/// <summary>Destination inside Observation for the integrated observation result of 1 Process × 1 Tick (writing the session, capturing screenshots, relaying to public events).</summary>
/// <remarks>
/// ObservationTickUpdate is a live reading boundary valid only while the callback is running, so it must not be held or reused later.
/// </remarks>
internal interface IObservationTickCallback
{
    void OnObservationTick(ObservationTickUpdate observationTickUpdate);
}
