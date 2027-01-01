using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Docs;

/// <summary>Violation at one place in a document. <paramref name="Term"/> is the term matched against the exception table (name, path, heading, or the text that matched).</summary>
public sealed record DocumentViolation(string Document, int Line, string Term, string Reason);

/// <summary>Allows something as written on purpose (document, term, reason). The reason must not be empty.</summary>
public sealed record DocumentException(string Document, string Term, string Reason);

/// <summary>Subtracts the exceptions from the violations, and makes the rest and "exceptions that match nothing" red (so that no exception is left behind after a fix).</summary>
public static class DocumentExceptions
{
    public static IReadOnlyList<RuleFinding> Apply(IEnumerable<DocumentViolation> violations, IReadOnlyList<DocumentException> exceptions)
    {
        var all = violations.ToList();
        var used = new HashSet<DocumentException>();
        var findings = new List<RuleFinding>();
        foreach (var violation in all)
        {
            var exception = exceptions.FirstOrDefault(entry => entry.Document == violation.Document && entry.Term == violation.Term);
            if (exception is null)
                findings.Add(new RuleFinding($"{violation.Document}:{violation.Line}", violation.Reason));
            else
                used.Add(exception);
        }

        findings.AddRange(exceptions
            .Where(exception => !used.Contains(exception))
            .Select(exception => new RuleFinding(exception.Document, $"The exception \"{exception.Term}\" matches nothing. If it was fixed, delete it from the exception table")));
        findings.AddRange(exceptions
            .Where(exception => string.IsNullOrWhiteSpace(exception.Reason))
            .Select(exception => new RuleFinding(exception.Document, $"The exception \"{exception.Term}\" has no reason")));
        return findings;
    }
}
