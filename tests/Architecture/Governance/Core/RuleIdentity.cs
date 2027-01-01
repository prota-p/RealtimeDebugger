namespace RealtimeDebugger.Tests.Architecture.Governance.Core;

/// <summary>Identity of a rule, and the convention information passed to humans and AI on a violation. Owned by the policy side (consumer) and passed when the rule runs.</summary>
/// <param name="Id">Permanent rule ID (`Arch.{area}.{rule}`). It does not include the checking method, so it does not change even if the implementation changes.</param>
/// <param name="Description">What the convention requires. Becomes the heading of the failure message.</param>
/// <param name="FixGuidance">Fix guidance. For a convention that allows exceptions, the steps to register one are also written here.</param>
/// <remarks>The text of a rule is on the line that carries the ID in a document of the current rules (<c>Arch.Docs.RulesDocumented</c> checks in both directions).</remarks>
public sealed record RuleIdentity(string Id, string Description, string FixGuidance);
