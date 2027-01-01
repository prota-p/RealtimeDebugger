using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Trace;

/// <summary>The depth 0 summary of a variable value tied to a TraceHit, or an evaluation result node of an expression (Watch Expression or Inspect).</summary>
/// <param name="Name">Name of the variable, the Watch Expression, or the name of an expanded child (a member name, or `[2]`, `ElementAt(2)` for an element; appended to the parent's expression, it gives the child's expression).</param>
/// <param name="TypeName">Name of the runtime type of the value. Empty if unknown.</param>
/// <param name="Summary">Representation of the value (such as ToString). If it cannot be evaluated, the reason is written in `<…>`.</param>
/// <param name="Kind">Kind of the value.</param>
/// <param name="Children">Expanded children. Empty if not expanded.</param>
/// <param name="EvaluationStatus">Whether it could be evaluated. Anything other than Ok cannot be evaluated, and the reason is the kind and <paramref name="Summary"/>.</param>
/// <param name="IsNonPublic">Whether this is an expanded child that represents a non-public member. The Values pane groups these under "Non-Public members".</param>
/// <param name="ChildCastTypeName">Type to cast this node's expression to in the expressions of NeedsCast children (in a form that goes into the cast parentheses as is). Empty if no child needs a cast.</param>
/// <param name="NeedsCast">An expanded child that cannot be bound to the same member with the static type of the parent's expression (only in the runtime type, or another member by name hiding). Its expression casts the parent's expression.</param>
/// <param name="Sequence">State when the value is a sequence. null if not a sequence. If the elements were copied, <paramref name="Children"/> has only elements (members are not mixed in).</param>
/// <param name="OriginalLength">Original length (in characters) when Summary was cut by the chars of the extent. null for a node that was not cut or is not the value the expression points to.</param>
/// <param name="IsNodeLimited">The limit on the number of nodes for one value was reached, and nothing below this node was copied.</param>
/// <remarks>
/// In Control API responses, if <paramref name="IsNonPublic"/>, <paramref name="ChildCastTypeName"/>, <paramref name="NeedsCast"/>, <paramref name="Sequence"/>,
/// <paramref name="OriginalLength"/>, or <paramref name="IsNodeLimited"/> has the default value (false, empty, none), the whole field is not written (if a field is absent, it has the default value).
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public sealed record VariableNode(
    string Name,
    string TypeName,
    string Summary,
    VariableKind Kind,
    IReadOnlyList<VariableNode> Children,
    EvaluationStatus EvaluationStatus = EvaluationStatus.Ok,
    bool IsNonPublic = false,
    string ChildCastTypeName = "",
    bool NeedsCast = false,
    SequenceState? Sequence = null,
    int? OriginalLength = null,
    bool IsNodeLimited = false);
