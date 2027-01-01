using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Rename;

namespace RealtimeDebugger.Dev.RefactorCli.Commands;

/// <summary>Applies multiple renames with a single solution load.</summary>
/// <remarks>
/// The Solution is updated each time a rename is applied, so the following symbols are resolved from the updated Solution.
/// Therefore, when "renaming a type and then renaming a member of that type", the metadata name in the later line
/// must be written with the new type name (the order in the file is the order of application).
/// </remarks>
internal sealed class RenameBatchCommand : IRefactorCommand
{
    private Options? _options;

    public string Name => "rename-batch";

    public string UsageLine =>
        "rename-batch --solution <.slnx|.sln|.csproj> --pairs <file> [--include-strings] [--exclude-comments] [--rename-file]";

    public IReadOnlyList<string> Examples =>
    [
        "rename-batch --solution RealtimeDebugger.slnx --pairs renames.txt --dry-run --show-diff",
    ];

    public bool TryParseOptions(IReadOnlyList<string> args)
    {
        string? pairsPath = null;
        bool includeStrings = false, excludeComments = false, renameFile = false;

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--pairs" when i + 1 < args.Count:
                    pairsPath = args[++i];
                    break;
                case "--include-strings":
                    includeStrings = true;
                    break;
                case "--exclude-comments":
                    excludeComments = true;
                    break;
                case "--rename-file":
                    renameFile = true;
                    break;
                default:
                    Console.Error.WriteLine($"Unknown option: {args[i]}");
                    return false;
            }
        }

        if (pairsPath == null)
        {
            Console.Error.WriteLine("rename-batch requires --pairs.");
            return false;
        }

        var pairs = ReadPairs(pairsPath);
        if (pairs == null)
        {
            return false;
        }

        _options = new Options(pairs, includeStrings, excludeComments, renameFile);
        return true;
    }

    public async Task<CommandResult> ExecuteAsync(Solution solution)
    {
        var options = _options ?? throw new InvalidOperationException("Call TryParseOptions first.");

        var current = solution;
        var unresolved = new List<string>();

        for (var i = 0; i < options.Pairs.Count; i++)
        {
            var (symbolName, newName) = options.Pairs[i];
            var symbol = await SymbolRenameSupport.FindSymbolAsync(current, symbolName);
            if (symbol == null)
            {
                Console.Error.WriteLine($"  [{i + 1}/{options.Pairs.Count}] Cannot resolve: {symbolName}");
                unresolved.Add(symbolName);
                continue;
            }

            Console.WriteLine($"  [{i + 1}/{options.Pairs.Count}] {symbol.Kind} {symbol.ToDisplayString()} → {newName}");

            // Build the options per symbol (--rename-file takes effect only for type renames)
            var renameOptions = SymbolRenameSupport.BuildOptions(
                symbol, options.IncludeStrings, options.ExcludeComments, options.RenameFile);

            current = await Renamer.RenameSymbolAsync(current, symbol, renameOptions, newName);
        }

        if (unresolved.Count > 0)
        {
            // Treat the batch as one unit. If even one cannot be resolved, apply nothing
            // (applying happens once at the end, so no file has been changed when stopping at this point).
            // All of them are resolved before reporting so that one execution brings out all the mistakes.
            Console.Error.WriteLine();
            Console.Error.WriteLine($"{unresolved.Count} symbol(s) could not be resolved. Nothing applied:");
            foreach (var symbolName in unresolved)
            {
                Console.Error.WriteLine($"  - {symbolName}");
            }

            Console.Error.WriteLine("(To rename a member after renaming its type, write the later line with the new type name.)");
            return CommandResult.Failure(2);
        }

        return CommandResult.Success(current);
    }

    /// <summary>Reads a file with one pair per line (separated by whitespace). Blank lines and lines starting with # are ignored.</summary>
    private static IReadOnlyList<(string SymbolName, string NewName)>? ReadPairs(string path)
    {
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"--pairs file not found: {path}");
            return null;
        }

        var pairs = new List<(string, string)>();
        var lines = File.ReadAllLines(path);

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
            {
                Console.Error.WriteLine($"{path}({i + 1}): Expected two fields, '<metadata name> <new name>': {line}");
                return null;
            }

            pairs.Add((parts[0], parts[1]));
        }

        if (pairs.Count == 0)
        {
            Console.Error.WriteLine($"--pairs file contains no renames: {path}");
            return null;
        }

        return pairs;
    }

    private sealed record Options(
        IReadOnlyList<(string SymbolName, string NewName)> Pairs,
        bool IncludeStrings,
        bool ExcludeComments,
        bool RenameFile);
}
