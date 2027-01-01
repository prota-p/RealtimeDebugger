using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Trace;

/// <summary>Kind of the value of a Trace Value.</summary>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum VariableKind
{
    /// <summary>The kind is unknown (version mismatch).</summary>
    Unspecified = 0,

    /// <summary>The value is null.</summary>
    Null = 1,

    /// <summary>A value such as a number, a boolean, or a character.</summary>
    Primitive = 2,

    /// <summary>A string.</summary>
    String = 3,

    /// <summary>Any other object (can be expanded).</summary>
    Object = 4,

    /// <summary>Result of an expression that returns no value (a void method call). The expression ran, but there is no value.</summary>
    Void = 5
}
