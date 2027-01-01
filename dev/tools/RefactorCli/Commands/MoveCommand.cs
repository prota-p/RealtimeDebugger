using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Rename;

namespace RealtimeDebugger.Dev.RefactorCli.Commands;

/// <summary>Moves a file to another folder, syncs the namespace with the folder structure, and updates the referencing side too.</summary>
/// <remarks>
/// The namespace is derived from the project's default namespace + the folder structure (this matches the structure of this repository).
/// While <see cref="ChangeNamespaceCommand"/> operates on usings at the syntax level, this one involves semantic analysis, so
/// it works correctly only when compilation succeeds.
/// </remarks>
internal sealed class MoveCommand : IRefactorCommand
{
    private Options? _options;

    public string Name => "move";

    public string UsageLine =>
        "move --solution <.slnx|.sln|.csproj> --file <path> --to-folder <folder relative to the project>";

    public IReadOnlyList<string> Examples =>
    [
        "move --solution RealtimeDebugger.slnx --file src/Protocol/Domain/Models/IProtocolMessage.cs --to-folder Messages --dry-run --show-diff",
    ];

    public bool TryParseOptions(IReadOnlyList<string> args)
    {
        string? filePath = null;
        string? toFolder = null;

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--file" when i + 1 < args.Count:
                    filePath = args[++i];
                    break;
                case "--to-folder" when i + 1 < args.Count:
                    toFolder = args[++i];
                    break;
                default:
                    Console.Error.WriteLine($"Unknown option: {args[i]}");
                    return false;
            }
        }

        if (filePath == null || toFolder == null)
        {
            Console.Error.WriteLine("move requires --file and --to-folder.");
            return false;
        }

        _options = new Options(filePath, toFolder);
        return true;
    }

    public async Task<CommandResult> ExecuteAsync(Solution solution)
    {
        var options = _options ?? throw new InvalidOperationException("Call TryParseOptions first.");

        var fullPath = Path.GetFullPath(options.FilePath);
        var document = solution.Projects
            .SelectMany(project => project.Documents)
            .FirstOrDefault(d => d.FilePath != null
                && string.Equals(Path.GetFullPath(d.FilePath), fullPath, StringComparison.OrdinalIgnoreCase));

        if (document == null)
        {
            Console.Error.WriteLine($"Document not found in solution: {options.FilePath}");
            return CommandResult.Failure(2);
        }

        var newFolders = options.ToFolder.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        Console.WriteLine($"Target: {document.Project.Name} / {string.Join('/', document.Folders)}/{document.Name} → {string.Join('/', newFolders)}/{document.Name}");

        var actionSet = await Renamer.RenameDocumentAsync(
            document, new DocumentRenameOptions(), document.Name, newFolders);
        if (actionSet.ApplicableActions.IsEmpty)
        {
            Console.WriteLine("No applicable actions (the destination may be the same as the current location).");
            return CommandResult.Success(solution);
        }

        foreach (var action in actionSet.ApplicableActions)
        {
            Console.WriteLine($"  action: {action.GetDescription(null)}");
        }

        var movedSolution = await actionSet.UpdateSolutionAsync(solution, CancellationToken.None);

        // MSBuildWorkspace cannot apply changes to a document's folders or path (NotSupportedException).
        // By taking only the text out of the moved Solution and putting it back on the original Solution,
        // create "a Solution that has only the text changes (the namespace rewrite and the reference updates)".
        // Reverting (WithDocumentFolders, etc.) would remain as a change to DocumentInfo, so build it from the original Solution.
        // PendingFileMove does the physical move.
        var textOnlySolution = solution;
        foreach (var changedId in movedSolution.GetChanges(solution)
                     .GetProjectChanges()
                     .SelectMany(projectChanges => projectChanges.GetChangedDocuments()))
        {
            var changedText = await movedSolution.GetDocument(changedId)!.GetTextAsync();
            textOnlySolution = textOnlySolution.WithDocumentText(changedId, changedText);
        }

        var toPath = Path.Combine(
            Path.GetDirectoryName(document.Project.FilePath)!,
            Path.Combine(newFolders),
            document.Name);

        return CommandResult.Success(textOnlySolution, new PendingFileMove(document.FilePath!, toPath));
    }

    private sealed record Options(string FilePath, string ToFolder);
}
