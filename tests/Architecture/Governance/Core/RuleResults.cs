namespace RealtimeDebugger.Tests.Architecture.Governance.Core;

/// <summary>Assembles the findings into a <see cref="RuleResult"/> of the common form. The format of the failure message is unified here for all rules.</summary>
public static class RuleResults
{
    public static RuleResult From(RuleIdentity identity, IReadOnlyList<RuleFinding> findings)
    {
        if (findings.Count == 0)
            return RuleResult.Satisfied(identity);

        var violations = findings
            .Select(finding => new ArchitectureViolation(identity.Id, finding.Location, finding.Reason))
            .ToList();

        var locations = violations.Select(violation =>
            violation.Reason is null ? $"  {violation.Location}" : $"  {violation.Location} {violation.Reason}");

        var message =
            $"[{identity.Id}] {identity.Description}\n" +
            $"Violations:\n{string.Join("\n", locations)}\n" +
            $"Rule: search the documents for {identity.Id} to read the rule\n" +
            $"Fix: {identity.FixGuidance}";

        return new RuleResult(identity, violations, message);
    }
}
