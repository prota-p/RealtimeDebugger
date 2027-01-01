using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RealtimeDebugger.Dev.RefactorCli.Commands;

/// <summary>Operates on using directives in bulk, per namespace.</summary>
/// <remarks>
/// The point of this command is that it decides at the syntax level (whether the using directive is present). It does not depend on semantic analysis, so
/// it works even when the destination namespace does not exist yet and compilation is broken
/// (e.g. right after changing the package of a proto, to recover the referencing files by adding usings).
/// The cost is that it also adds to to files that have a using of from but do not use the moved types.
/// Surplus usings are assumed to be cleaned up with IDE0005 of dotnet format; this command makes no effort to do so.
/// </remarks>
internal sealed class ChangeNamespaceCommand : IRefactorCommand
{
    private Options? _options;

    public string Name => "change-namespace";

    public string UsageLine =>
        "change-namespace --solution <.slnx|.sln|.csproj> --from <namespace> --to <namespace> [--mode add|replace]";

    public IReadOnlyList<string> Examples =>
    [
        "change-namespace --solution RealtimeDebugger.slnx --from RealtimeDebugger.Protocol.Domain.Models --to RealtimeDebugger.Protocol.Messages --mode add --dry-run --show-diff",
    ];

    public bool TryParseOptions(IReadOnlyList<string> args)
    {
        string? from = null;
        string? to = null;
        var replace = false;

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--from" when i + 1 < args.Count:
                    from = args[++i];
                    break;
                case "--to" when i + 1 < args.Count:
                    to = args[++i];
                    break;
                case "--mode" when i + 1 < args.Count:
                    var mode = args[++i];
                    if (mode is not ("add" or "replace"))
                    {
                        Console.Error.WriteLine($"--mode must be add or replace: {mode}");
                        return false;
                    }

                    replace = mode == "replace";
                    break;
                default:
                    Console.Error.WriteLine($"Unknown option: {args[i]}");
                    return false;
            }
        }

        if (from == null || to == null)
        {
            Console.Error.WriteLine("change-namespace requires --from and --to.");
            return false;
        }

        _options = new Options(from, to, replace);
        return true;
    }

    public async Task<CommandResult> ExecuteAsync(Solution solution)
    {
        var options = _options ?? throw new InvalidOperationException("Call TryParseOptions first.");

        Console.WriteLine($"Target: using {options.From}; → {(options.Replace ? $"replace with using {options.To};" : $"add using {options.To};")}");

        var newSolution = solution;
        var matchedDocuments = 0;

        foreach (var project in solution.Projects)
        {
            foreach (var document in project.Documents)
            {
                if (IsGenerated(document))
                {
                    continue;
                }

                var root = await document.GetSyntaxRootAsync();
                if (root == null)
                {
                    continue;
                }

                var newRoot = Rewrite(root, options);
                if (newRoot == null)
                {
                    continue;
                }

                matchedDocuments++;
                newSolution = newSolution.WithDocumentSyntaxRoot(document.Id, newRoot);
            }
        }

        if (matchedDocuments == 0)
        {
            Console.WriteLine($"No files contain using {options.From};");
        }

        return CommandResult.Success(newSolution);
    }

    /// <summary>Excludes files under bin / obj (generated code such as protobuf).</summary>
    private static bool IsGenerated(Document document)
    {
        var path = document.FilePath;
        if (path == null)
        {
            return true;
        }

        var separator = Path.DirectorySeparatorChar;
        return path.Contains($"{separator}obj{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}bin{separator}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns null if the target using is not present.</summary>
    private static SyntaxNode? Rewrite(SyntaxNode root, Options options)
    {
        var matches = root.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .Where(u => IsPlainUsingOf(u, options.From))
            .ToArray();

        if (matches.Length == 0)
        {
            return null;
        }

        if (options.Replace)
        {
            return root.ReplaceNodes(matches, (original, _) => BuildUsing(options.To, original));
        }

        // add: do not change files that already have a using of to
        if (root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => IsPlainUsingOf(u, options.To)))
        {
            return null;
        }

        // Even with multiple matches in the same file, add only one using (avoids duplicate additions per namespace scope)
        var anchor = matches[0];
        var newUsing = BuildUsing(options.To, anchor);
        var (target, insertBefore) = FindInsertPosition(anchor, options.To);

        return insertBefore
            ? root.InsertNodesBefore(target, [newUsing])
            : root.InsertNodesAfter(target, [newUsing]);
    }

    /// <summary>Whether it is a plain `using X;` without alias / static / global.</summary>
    private static bool IsPlainUsingOf(UsingDirectiveSyntax directive, string namespaceName)
        => directive.Alias == null
            && directive.StaticKeyword.IsKind(SyntaxKind.None)
            && directive.GlobalKeyword.IsKind(SyntaxKind.None)
            && directive.Name?.ToString() == namespaceName;

    /// <summary>Creates a using directive that inherits the trivia (indentation, line breaks) of the anchor.</summary>
    private static UsingDirectiveSyntax BuildUsing(string namespaceName, UsingDirectiveSyntax anchor)
        => SyntaxFactory.ParseCompilationUnit($"using {namespaceName};").Usings[0]
            .WithLeadingTrivia(anchor.GetLeadingTrivia())
            .WithTrailingTrivia(anchor.GetTrailingTrivia());

    /// <summary>Decides the insertion position. If the sibling usings are in lexicographic order, keeps that order; otherwise, puts it right after the anchor.</summary>
    private static (SyntaxNode Target, bool InsertBefore) FindInsertPosition(UsingDirectiveSyntax anchor, string newNamespace)
    {
        var siblings = GetSiblingUsings(anchor);
        var names = siblings.Select(u => u.Name?.ToString() ?? string.Empty).ToArray();

        var isSorted = names
            .Zip(names.Skip(1), (a, b) => string.CompareOrdinal(a, b) <= 0)
            .All(ordered => ordered);

        if (!isSorted)
        {
            return (anchor, false);
        }

        for (var i = 0; i < siblings.Count; i++)
        {
            if (string.CompareOrdinal(names[i], newNamespace) > 0)
            {
                return (siblings[i], true);
            }
        }

        return (siblings[^1], false);
    }

    private static IReadOnlyList<UsingDirectiveSyntax> GetSiblingUsings(UsingDirectiveSyntax directive)
        => directive.Parent switch
        {
            CompilationUnitSyntax compilationUnit => compilationUnit.Usings,
            BaseNamespaceDeclarationSyntax namespaceDeclaration => namespaceDeclaration.Usings,
            _ => [directive],
        };

    private sealed record Options(string From, string To, bool Replace);
}
