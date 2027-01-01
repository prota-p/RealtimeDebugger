using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;

/// <summary>One group that was found. <paramref name="Key"/> is the term that identifies the group (the sequence of its members), and <paramref name="Description"/> is the content shown in the red message.</summary>
public sealed record FoundGroup(string Key, string Description);

/// <summary>Group that a human judged and allowed (the reason must not be empty).</summary>
public sealed record JudgedGroup(string Key, string Reason);

/// <summary>
/// Rule that checks that the groups a machine found (such as duplicates) match the list a human judged and allowed.
/// Makes red the groups not in the list (newly created, or gained a member) and the groups in the list that no longer appear.
/// </summary>
/// <remarks>
/// Puts things where a machine cannot decide "whether to fix or allow" on the gate, in a form that leaves a record of the judgment (the diff of the list). The caller holds how groups are found.
/// </remarks>
public static class JudgedGroupRule
{
    public static RuleResult Scan(IReadOnlyList<FoundGroup> found, IReadOnlyList<JudgedGroup> judged, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(judged.Count + found.Count, $"Groups for {identity.Id}");
        return RuleResults.From(identity, Find(found, judged));
    }

    /// <summary>Returns groups without a judgment, judgments that no longer appear, and judgments without a reason (public for self-tests).</summary>
    public static IReadOnlyList<RuleFinding> Find(IReadOnlyList<FoundGroup> found, IReadOnlyList<JudgedGroup> judged)
    {
        var judgedKeys = judged.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        var foundKeys = found.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. found.Where(group => !judgedKeys.Contains(group.Key))
                .Select(group => new RuleFinding(group.Key, $"The group has not been judged: {group.Description}")),
            .. judged.Where(entry => !foundKeys.Contains(entry.Key))
                .Select(entry => new RuleFinding(entry.Key, "It is in the list but no longer appears. If it was fixed, delete it from the list")),
            .. judged.Where(entry => string.IsNullOrWhiteSpace(entry.Reason))
                .Select(entry => new RuleFinding(entry.Key, "It has no reason for being allowed")),
        ];
    }
}
