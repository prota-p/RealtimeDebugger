using System;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;

/// <summary>One variable that expressions can refer to (its name and static type). Its position in the list is the position in the value array (object?[]), following the variable order contract of the Instrumentation Map.</summary>
/// <remarks>A variable whose static type could not be resolved also stays in the list (to keep the positions) and holds the reason. It is rejected as TypeUnresolved only when an expression refers to it.</remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed class ExpressionScopeVariable
{
    private ExpressionScopeVariable(string name, Type? staticType, string unresolvedReason)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        StaticType = staticType;
        UnresolvedReason = unresolvedReason;
    }

    public string Name { get; }

    /// <summary>Static type. If null, <see cref="UnresolvedReason"/> is the reason.</summary>
    public Type? StaticType { get; }

    public string UnresolvedReason { get; }

    public static ExpressionScopeVariable Resolved(string name, Type staticType) =>
        new(name, staticType ?? throw new ArgumentNullException(nameof(staticType)), string.Empty);

    public static ExpressionScopeVariable Unresolved(string name, string reason) =>
        new(name, null, reason ?? throw new ArgumentNullException(nameof(reason)));
}
