using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Transformation.Domain.Models.Planning;

/// <summary>Root of the route for loading the value of a variable.</summary>
[DomainRole(DomainRole.ValueObject)]
internal enum VariableRouteRoot
{
    /// <summary>`ldarg.0` (this of an instance method. byref for a struct).</summary>
    This,

    /// <summary>Argument (0-based position excluding this).</summary>
    Argument,

    /// <summary>Local slot.</summary>
    Local,
}

/// <summary>Route for loading the value of a variable. From the root (this / argument / local), follows fields of the own module in order.</summary>
/// <remarks>
/// The plan holds only metadata tokens, not Cecil types (the applying side makes instantiated field references from the tokens).
/// Fields of generic display classes and state machines are instantiated by the applying side with the type arguments of the root type.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed record VariableRoute(VariableRouteRoot Root, int RootIndex, IReadOnlyList<int> FieldTokens)
{
    public static VariableRoute ThisRoot { get; } = new(VariableRouteRoot.This, 0, []);

    public VariableRoute Then(int fieldToken) => this with { FieldTokens = [.. FieldTokens, fieldToken] };

    /// <summary>Whether it goes through a display class (when a variable of the same name is visible by 2 routes, this one is authoritative after capture).</summary>
    public bool ThroughDisplayClass { get; init; }

    public bool Equals(VariableRoute? other) =>
        other is not null && Root == other.Root && RootIndex == other.RootIndex && FieldTokens.SequenceEqual(other.FieldTokens);

    public override int GetHashCode() => HashCode.Combine(Root, RootIndex, FieldTokens.Count);
}
