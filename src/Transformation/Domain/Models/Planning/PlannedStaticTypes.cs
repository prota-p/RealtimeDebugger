using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Transformation.Domain.Models.Planning;

/// <summary>Table of the static types of variables (StaticTypes of the Map). The order is the staticTypeId, and the same type is merged into one number.</summary>
/// <remarks>
/// Type identity is judged by the type name (CLR type name with the assembly name). Within the plan of one assembly, the same name refers to the same type.
/// The numbers are used by both the Map (<see cref="IdOf"/>) and the "method that returns a type from a number" added by the applying side.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed class PlannedStaticTypes
{
    private readonly Dictionary<string, int> _ids;

    private PlannedStaticTypes(IReadOnlyList<string> names)
    {
        Names = names;
        _ids = names.Select((name, id) => (name, id)).ToDictionary(pair => pair.name, pair => pair.id, StringComparer.Ordinal);
    }

    /// <summary>List of type names (the position is the number).</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>Assigns numbers to types in order of first appearance, by statement order and variable order. Variables whose type name is null (types containing a type parameter) do not go in the table.</summary>
    public static PlannedStaticTypes Number(IEnumerable<PlannedStatement> statements) =>
        new([.. statements.SelectMany(statement => statement.Locals).Select(variable => variable.StaticTypeName).OfType<string>().Distinct(StringComparer.Ordinal)]);

    /// <summary>Number of the static type of a variable. null if the type name is null.</summary>
    public int? IdOf(PlannedVariable variable) => variable.StaticTypeName is { } name ? _ids[name] : null;
}
