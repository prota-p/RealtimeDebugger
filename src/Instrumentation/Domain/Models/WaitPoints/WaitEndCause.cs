using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;

/// <summary>Reason a thread left the gate. Mapped 1:1 to <see cref="Protocol.Messages.WaitEndReason"/> on the wire.</summary>
[DomainRole(DomainRole.ValueObject)]
internal enum WaitEndCause
{
    /// <summary>The time limit came.</summary>
    Elapsed,

    /// <summary>Release by a configuration change (changing or removing the entry = a Resume edit).</summary>
    Resume,

    /// <summary>Fail-open release by debuggee shutdown.</summary>
    Shutdown,

    /// <summary>Fail-open release by Debugger disconnect.</summary>
    Disconnect,
}
