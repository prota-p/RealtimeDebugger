using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Transformation.Domain.Models.Planning;

/// <summary>The line for which documents are instrumented: those under the project directory and not under an excluded directory (obj / bin).</summary>
/// <remarks>
/// Generated code (output of a Source Generator) either goes under obj or is not on disk. Planning checks whether it is on disk with
/// <see cref="Services.ISourceFileSystem"/>. A future opt-in (adding generated code by generator or path pattern) goes here.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed record SourceDocumentPolicy(string ProjectDirectory, IReadOnlyList<string> ExcludedDirectories)
{
    public bool Admits(string documentPath)
    {
        if (!Path.IsPathRooted(documentPath))
        {
            return false;
        }

        var full = Path.GetFullPath(documentPath);
        return IsUnder(full, ProjectDirectory) && !ExcludedDirectories.Any(excluded => IsUnder(full, excluded));
    }

    private static bool IsUnder(string path, string directory)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
