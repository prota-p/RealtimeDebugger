using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>What the names and paths in documents are matched against, out of the content of the repository.</summary>
/// <param name="Words">Names that appear as words in files other than md (collected as text, without parsing declarations).</param>
/// <param name="Files">Files of the repository (relative to the root, separated by <c>/</c>).</param>
/// <param name="IgnoredByGit">Returns those of the passed paths that <c>.gitignore</c> matches (storage locations of generated output).</param>
/// <param name="DevCommands">Subcommands of the development entry point (<c>dotnet dev.cs</c>).</param>
public sealed record CodeInventory(
    IReadOnlySet<string> Words,
    IReadOnlyList<string> Files,
    Func<IReadOnlyCollection<string>, IReadOnlySet<string>> IgnoredByGit,
    IReadOnlySet<string> DevCommands);

/// <summary>
/// Rule that checks that names, paths and <c>dotnet dev.cs</c> subcommands written as code in the documents of the current rules exist in the repository.
/// </summary>
/// <remarks>
/// Matches as text and does not parse declarations. A name is taken to exist if it appears as a word in a file other than md (names of the BCL, MSBuild and Blazor that code uses also pass,
/// and a name left only in documents turns red. A name left only in comments is missed). Not applied to a task or inv in progress, because they are written while investigating outside APIs.
/// </remarks>
public static partial class CodeNameRule
{
    /// <summary>Extensions of the files names are collected from (md, and the backlog tsv, which would be a copy of the documents, are not included).</summary>
    public static readonly string[] SourceExtensions =
        [".cs", ".razor", ".cshtml", ".props", ".targets", ".csproj", ".slnx", ".json", ".js", ".css", ".html", ".proto", ".xml", ".config", ".asmdef",
         ".ps1", ".bat", ".cmd", ".vbs", ".sh"];

    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, CodeInventory inventory,
        IReadOnlyList<DocumentException> exceptions, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(inventory.Words.Count, $"Names to compare with for {identity.Id}");
        ScanGuard.EnsureNotEmpty(inventory.DevCommands.Count, $"Subcommands of dotnet dev.cs for {identity.Id}");
        return RuleResults.From(identity, DocumentExceptions.Apply(Find(tree, documents, inventory), exceptions));
    }

    /// <summary>Collects names (shared by the self-tests and the loading in the tests).</summary>
    public static HashSet<string> CollectWords(IEnumerable<string> texts)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in texts)
        {
            foreach (Match word in Word().Matches(text))
                words.Add(word.Value);
        }

        return words;
    }

    /// <summary>Returns names, paths and subcommands that do not exist (public for self-tests).</summary>
    public static IReadOnlyList<DocumentViolation> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, CodeInventory inventory)
    {
        var violations = new List<DocumentViolation>();
        var pathCandidates = new List<(string Document, int Line, string Path)>();
        foreach (var document in documents.Where(document => document.Kind == DocumentKind.Current))
        {
            var text = tree.Read(document.Path);
            var directory = RepositoryPath.DirectoryOf(document.Path);
            foreach (var (fragment, line) in MarkdownText.CodeFragments(text))
            {
                foreach (Match name in Word().Matches(fragment))
                {
                    if (IsPascalCaseName(name.Value) && !inventory.Words.Contains(name.Value))
                        violations.Add(new DocumentViolation(document.Path, line + LineOffset(fragment, name.Index), name.Value,
                            $"`{name.Value}` is not in the code of the repository"));
                }

                foreach (Match command in DevCommand().Matches(fragment))
                {
                    if (!inventory.DevCommands.Contains(command.Groups[1].Value))
                        violations.Add(new DocumentViolation(document.Path, line + LineOffset(fragment, command.Index), command.Value,
                            $"`{command.Value}` is not a subcommand of the development entry point"));
                }

                if (AsPath(fragment) is { } path && !Exists(tree, inventory.Files, directory, path))
                    pathCandidates.Add((document.Path, line, path));
            }
        }

        // For storage locations of generated output, .gitignore is asked both from the place of the document and from the root (UnityDebuggee/Library/ in dev/unity/README.md)
        var asked = pathCandidates
            .SelectMany(candidate => GeneratedForms(candidate.Document, candidate.Path))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var generated = asked.Count == 0 ? new HashSet<string>() : inventory.IgnoredByGit(asked);
        violations.AddRange(pathCandidates
            .Where(candidate => !GeneratedForms(candidate.Document, candidate.Path).Any(generated.Contains))
            .Select(candidate => new DocumentViolation(candidate.Document, candidate.Line, candidate.Path,
                $"`{candidate.Path}` is not in the repository (it matches neither from the place of the document, nor from the root, nor the end of a file path, and it is not generated output in .gitignore)")));

        return [.. violations.OrderBy(violation => violation.Document, StringComparer.Ordinal).ThenBy(violation => violation.Line)];
    }

    /// <summary>Word with two or more uppercase letters and with lowercase letters (<c>TracerOrchestrator</c>, <c>IUiText</c>). Example names that contain <c>Xxx</c> or <c>RTDxxxx</c> are excluded.</summary>
    private static bool IsPascalCaseName(string word) =>
        char.IsAsciiLetterUpper(word[0]) && word.Count(char.IsAsciiLetterUpper) >= 2 && word.Any(char.IsAsciiLetterLower) &&
        !word.Contains("xxx", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Code span matched as a path: one with no whitespace that contains <c>/</c>. Excludes URLs and their paths (<c>/api/runs</c>), home and absolute paths,
    /// those that contain a part to be replaced (<c>&lt;name&gt;</c>, <c>NN</c>, <c>...</c>) or a wildcard, and MIME types.
    /// </summary>
    private static string? AsPath(string fragment)
    {
        if (fragment.Contains('\n') || fragment.Any(char.IsWhiteSpace) || !fragment.Contains('/'))
            return null;
        // A Japanese part (module/機能) is a part to be replaced
        if (fragment.StartsWith('/') || fragment.StartsWith('~') || fragment.Contains("://", StringComparison.Ordinal) ||
            (fragment.Length > 1 && fragment[1] == ':') || Mime().IsMatch(fragment) || fragment.Any(character => character > '\u007f') ||
            fragment.IndexOfAny(['<', '>', '*', '{', '}', '?', '=', '#', '|', '$', '%', '"', '\'', '(', '[']) >= 0 ||
            fragment.Contains("NN", StringComparison.Ordinal) || fragment.Contains("YYYY", StringComparison.Ordinal) ||
            fragment.Contains("...", StringComparison.Ordinal))
            return null;
        var path = (fragment.StartsWith("./", StringComparison.Ordinal) ? fragment[2..] : fragment).TrimEnd('/');
        // The storage location of git (.git/config) is not content of the working tree. In a worktree .git is a file, so it cannot be matched on disk
        if (path.StartsWith(".git/", StringComparison.Ordinal))
            return null;
        // A single folder name (session/) is a name inside the storage location that the surrounding text indicates, so it is not matched
        return path.Contains('/') ? path : null;
    }

    private static bool Exists(DocumentTree tree, IReadOnlyList<string> files, string directory, string path)
    {
        if (RepositoryPath.Combine(directory, path) is { } sibling && tree.Exists(sibling))
            return true;
        if (RepositoryPath.Combine(string.Empty, path) is { } fromRoot && tree.Exists(fromRoot))
            return true;
        // Written from the middle of the location (Components/Shared/ToolButton.razor). It is enough that the end of a file or folder matches.
        // The location of a type with the extension omitted (DevCli/Git) is compared with the end of the file without its extension
        var asFile = "/" + path;
        var asFolder = "/" + path + "/";
        return files.Any(file =>
        {
            var rooted = "/" + file;
            return rooted.EndsWith(asFile, StringComparison.Ordinal) || rooted.Contains(asFolder, StringComparison.Ordinal) ||
                   WithoutExtension(rooted).EndsWith(asFile, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// Forms used to ask .gitignore. A line that matches only folders (<c>.rtd/session/</c>) does not match a folder that is not on disk (a fresh clone in CI),
    /// so it is also asked as a file inside the folder. Asking with a trailing <c>/</c> makes an empty line of a .gitignore checked out with CRLF match every folder.
    /// </summary>
    private static IEnumerable<string> GeneratedForms(string document, string path)
    {
        if (RepositoryPath.Combine(RepositoryPath.DirectoryOf(document), path) is { } sibling)
        {
            yield return sibling;
            yield return sibling + ChildProbe;
        }

        if (RepositoryPath.Combine(string.Empty, path) is { } fromRoot)
        {
            yield return fromRoot;
            yield return fromRoot + ChildProbe;
        }
    }

    /// <summary>Name added when asking as a file inside the folder.</summary>
    public const string ChildProbe = "/_";

    private static string WithoutExtension(string path)
    {
        var name = path.LastIndexOf('/');
        var dot = path.IndexOf('.', name + 1);
        return dot < 0 ? path : path[..dot];
    }

    private static int LineOffset(string fragment, int index) => fragment.AsSpan(0, index).Count('\n');

    [GeneratedRegex(@"(?<![A-Za-z0-9_])[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Word();

    [GeneratedRegex(@"dotnet dev\.cs ([a-z][a-z\-]*)")]
    private static partial Regex DevCommand();

    [GeneratedRegex(@"^(?:text|application|image|audio|video|font|multipart)/[A-Za-z0-9.+\-]+$")]
    private static partial Regex Mime();
}
