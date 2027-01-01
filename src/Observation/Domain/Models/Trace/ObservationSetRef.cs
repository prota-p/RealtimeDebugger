using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Trace;

/// <summary>Observation Set pointed to from the fact side (the current set at that time). Does not hold the contents of the set, and does not change even if the set is later edited or deleted.</summary>
/// <remarks>
/// That the current set was switched is a fact of the debugger, and the debuggee does not know it (the Configuration Message carries what to observe per project, and not which set it came from).
/// It is held by the record of the first tick processed after the switch, so the hits of that tick can belong to either the set before or the set after.
/// Whether it is the same set is compared by <see cref="SetId"/> (a change of the name alone is not a switch).
/// </remarks>
/// <param name="SetId">Id of the set.</param>
/// <param name="Name">Name of the set at that time.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public sealed record ObservationSetRef(string SetId, string Name);
