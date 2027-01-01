namespace RealtimeDebugger.Tests.Architecture.Governance.Docs;

/// <summary>Kind of a document. Decides which checks are applied.</summary>
public enum DocumentKind
{
    /// <summary>Record that is not fixed even if documents move after it was written. Not checked.</summary>
    Record,

    /// <summary>Document in progress. Only its references are checked.</summary>
    Working,

    /// <summary>Current rules. All checks are applied.</summary>
    Current,
}

public sealed record DocumentEntry(string Path, DocumentKind Kind);

/// <summary>Classifies the Markdown of the repository by a rule, not by a list of paths.</summary>
/// <remarks>The caller passes the rule for classification. If it is not passed, all are current rules.</remarks>
public static class DocumentSet
{
    public static IReadOnlyList<DocumentEntry> Classify(IEnumerable<string> files, Func<string, DocumentKind>? kindOf = null) =>
        [.. files
            .Where(path => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .Select(path => new DocumentEntry(path, kindOf?.Invoke(path) ?? DocumentKind.Current))];
}
