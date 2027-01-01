namespace RealtimeDebugger.Tests.Architecture.Governance.Core;

/// <summary>Result of one run of a convention check. Makes no assertion, and holds only the judgment and the wording of the failure message (a boundary that does not depend on xUnit).</summary>
/// <param name="FailureMessage">Failure message when there are violations. Empty string if there are none.</param>
public sealed record RuleResult(
    RuleIdentity Identity,
    IReadOnlyList<ArchitectureViolation> Violations,
    string FailureMessage)
{
    public bool IsSatisfied => Violations.Count == 0;

    public static RuleResult Satisfied(RuleIdentity identity) => new(identity, [], string.Empty);
}
