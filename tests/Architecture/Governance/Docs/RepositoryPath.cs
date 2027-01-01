namespace RealtimeDebugger.Tests.Architecture.Governance.Docs;

/// <summary>Builds paths relative to the repository root (separated by <c>/</c>).</summary>
public static class RepositoryPath
{
    /// <summary>
    /// Turns a relative path written from the folder of a document into a path from the root. Null for one that leaves the root with <c>..</c> (neighboring repositories are not checked).
    /// </summary>
    public static string? Combine(string baseDirectory, string relative)
    {
        var segments = new List<string>();
        foreach (var segment in $"{baseDirectory}/{relative}".Split('/'))
        {
            if (segment is "" or ".")
                continue;
            if (segment == "..")
            {
                if (segments.Count == 0)
                    return null;
                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            segments.Add(segment);
        }

        return string.Join('/', segments);
    }

    public static string DirectoryOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path[..slash];
    }

    public static string FileNameOf(string path) => path[(path.LastIndexOf('/') + 1)..];
}
