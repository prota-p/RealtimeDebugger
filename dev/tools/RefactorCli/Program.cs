using Microsoft.Build.Locator;
using RealtimeDebugger.Dev.RefactorCli.Commands;

namespace RealtimeDebugger.Dev.RefactorCli;

/// <summary>
/// Refactoring CLI based on Roslyn. Unlike textual replacement such as sed, performs semantic transformations
/// (including references, overloads, and documentation comments).
/// </summary>
/// <remarks>
/// This tool performs destructive operations, so the convention is that all commands have --dry-run in common.
/// Check the contents before applying with --dry-run --show-diff.
/// </remarks>
internal static class Program
{
    private static readonly IRefactorCommand[] Commands =
        [new RenameCommand(), new RenameBatchCommand(), new ChangeNamespaceCommand(), new MoveCommand()];

    public static async Task<int> Main(string[] args)
    {
        // Settle the location of MSBuild before using MSBuildWorkspace (must be called before any Microsoft.Build type is loaded)
        MSBuildLocator.RegisterDefaults();
        return await RunAsync(args);
    }

    private static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        var command = Commands.FirstOrDefault(c => c.Name == args[0]);
        if (command == null)
        {
            Console.Error.WriteLine($"Unknown command: {args[0]}");
            PrintUsage();
            return 1;
        }

        var (commonOptions, commandArgs) = CommonOptions.Extract(args.AsSpan(1));
        if (commonOptions == null)
        {
            PrintUsage();
            return 1;
        }

        // Loading the solution takes tens of seconds, so reject mistakes in the arguments before loading
        if (!command.TryParseOptions(commandArgs))
        {
            PrintUsage();
            return 1;
        }

        using var session = await RefactorSession.OpenAsync(commonOptions.SolutionPath);

        var result = await command.ExecuteAsync(session.Solution);
        if (result.NewSolution == null)
        {
            return result.ExitCode;
        }

        return await session.ReportAndApplyAsync(result, commonOptions);
    }

    private static void PrintUsage()
    {
        Console.WriteLine("RefactorCli — Roslyn-based refactoring CLI");
        Console.WriteLine();
        Console.WriteLine("usage:");
        foreach (var command in Commands)
        {
            Console.WriteLine($"  {command.UsageLine}");
        }

        Console.WriteLine();
        Console.WriteLine("common options:");
        Console.WriteLine("  --solution <path>   Target solution / project (required)");
        Console.WriteLine("  --dry-run           Report what would change without applying it");
        Console.WriteLine("  --show-diff         Show the changes as a diff (recommended with --dry-run)");
        Console.WriteLine("  --verify            Compare the compilation errors before and after, and do not apply if there are new ones (default)");
        Console.WriteLine("  --no-verify         Skip the verification above (faster, but missed reference updates go undetected)");
        Console.WriteLine();
        Console.WriteLine("examples:");
        foreach (var example in Commands.SelectMany(c => c.Examples))
        {
            Console.WriteLine($"  {example}");
        }
    }
}
