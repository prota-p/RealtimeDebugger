using System;
using System.Diagnostics;

namespace RealtimeDebugger.Governance;

/// <summary>Role tag of a top-level type in the domain layer (checked by RTD1501). Not left in the artifacts.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Enum | AttributeTargets.Interface, AllowMultiple = false, Inherited = false)]
[Conditional("RTD_GOVERNANCE_METADATA")]
internal sealed class DomainRoleAttribute : Attribute
{
    public DomainRoleAttribute(DomainRole role) => Role = role;

    /// <summary>Role of the type.</summary>
    public DomainRole Role { get; }
}
