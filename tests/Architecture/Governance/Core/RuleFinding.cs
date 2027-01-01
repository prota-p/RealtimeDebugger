namespace RealtimeDebugger.Tests.Architecture.Governance.Core;

/// <summary>Place of violation that a rule detected (at the stage without a rule ID yet). Becomes an <see cref="ArchitectureViolation"/> when given a <see cref="RuleIdentity"/>.</summary>
/// <param name="Location">Place of the violation (fully qualified name of the type, or `&lt;path relative to the repository&gt;:&lt;line number&gt;`).</param>
/// <param name="Reason">Reason for each place of violation. Null when the Description of the rule alone is enough.</param>
public sealed record RuleFinding(string Location, string? Reason = null);
