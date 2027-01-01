using RealtimeDebugger.Governance;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

/// <summary>Compares whether two held states (per statement) have the same contents. Used so that, of the lists arriving every tick, the record holds only those of the ticks that changed.</summary>
[DomainRole(DomainRole.DomainService)]
internal static class HeldEquality
{
    public static bool AreSame(IReadOnlyDictionary<int, HeldStatement> left, IReadOnlyDictionary<int, HeldStatement> right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var (statementId, statement) in left)
        {
            if (!right.TryGetValue(statementId, out var other)
                || statement.Since != other.Since
                || !statement.Threads.SequenceEqual(other.Threads))
            {
                return false;
            }
        }

        return true;
    }
}
