using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Rename;

namespace RealtimeDebugger.Dev.RefactorCli.Commands;

/// <summary>Semantic rename of a symbol (type, member). References, overloads, and the contents of documentation comments follow too.</summary>
internal sealed class RenameCommand : IRefactorCommand
{
    private Options? _options;

    public string Name => "rename";

    public string UsageLine =>
        "rename --solution <.slnx|.sln|.csproj> --symbol <metadata name> --new-name <name> [--include-strings] [--exclude-comments] [--rename-file]";

    public IReadOnlyList<string> Examples =>
    [
        "rename --solution RealtimeDebugger.slnx --symbol RealtimeDebugger.Protocol.Messages.Encoding.StatementFlagBuffer --new-name StatementBitBuffer --dry-run --show-diff",
        "rename --solution RealtimeDebugger.slnx --symbol RealtimeDebugger.Protocol.Messages.Encoding.StatementFlagBuffer.ToArray --new-name ToWordArray",
    ];

    public bool TryParseOptions(IReadOnlyList<string> args)
    {
        string? symbol = null;
        string? newName = null;
        bool includeStrings = false, excludeComments = false, renameFile = false;

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--symbol" when i + 1 < args.Count:
                    symbol = args[++i];
                    break;
                case "--new-name" when i + 1 < args.Count:
                    newName = args[++i];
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

        if (symbol == null || newName == null)
        {
            Console.Error.WriteLine("rename requires --symbol and --new-name.");
            return false;
        }

        _options = new Options(symbol, newName, includeStrings, excludeComments, renameFile);
        return true;
    }

    public async Task<CommandResult> ExecuteAsync(Solution solution)
    {
        var options = _options ?? throw new InvalidOperationException("Call TryParseOptions first.");

        var symbol = await SymbolRenameSupport.FindSymbolAsync(solution, options.SymbolName);
        if (symbol == null)
        {
            SymbolRenameSupport.PrintSymbolNotFound(options.SymbolName);
            return CommandResult.Failure(2);
        }

        Console.WriteLine($"Target: {symbol.Kind} {symbol.ToDisplayString()}");

        var renameOptions = SymbolRenameSupport.BuildOptions(
            symbol, options.IncludeStrings, options.ExcludeComments, options.RenameFile);

        var newSolution = await Renamer.RenameSymbolAsync(solution, symbol, renameOptions, options.NewName);
        return CommandResult.Success(newSolution);
    }

    private sealed record Options(
        string SymbolName,
        string NewName,
        bool IncludeStrings,
        bool ExcludeComments,
        bool RenameFile);
}
