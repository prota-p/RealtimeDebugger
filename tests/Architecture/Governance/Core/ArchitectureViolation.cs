namespace RealtimeDebugger.Tests.Architecture.Governance.Core;

/// <summary>One violation of an architecture convention. Holds which rule it violates by itself (violations of several rules can be mixed and aggregated).</summary>
/// <param name="RuleId"><see cref="RuleIdentity.Id"/> of the violated rule.</param>
/// <param name="Location">Place of the violation (fully qualified name of the type, or `&lt;path relative to the repository&gt;:&lt;line number&gt;`).</param>
/// <param name="Reason">Reason for each place of violation. Null when the Description of the rule alone is enough.</param>
public sealed record ArchitectureViolation(string RuleId, string Location, string? Reason = null);
