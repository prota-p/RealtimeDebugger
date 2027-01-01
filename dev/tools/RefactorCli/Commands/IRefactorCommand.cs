using Microsoft.CodeAnalysis;

namespace RealtimeDebugger.Dev.RefactorCli.Commands;

/// <summary>Subcommand of RefactorCli. Takes a Solution as input and builds a new Solution.</summary>
/// <remarks>
/// Reporting and applying changes is not the responsibility of the command; <see cref="RefactorSession"/> does it.
/// Option parsing (<see cref="TryParseOptions"/>) is separate from execution because
/// loading the solution takes tens of seconds, so mistakes in the arguments are rejected before loading.
/// </remarks>
internal interface IRefactorCommand
{
    /// <summary>Command name (the first argument of the command line).</summary>
    string Name { get; }

    /// <summary>The one line shown in the usage.</summary>
    string UsageLine { get; }

    /// <summary>Examples shown in the usage.</summary>
    IReadOnlyList<string> Examples { get; }

    /// <summary>Parses the command-specific options. On failure, outputs an error and returns false.</summary>
    bool TryParseOptions(IReadOnlyList<string> args);

    /// <summary>Executes the transformation with the parsed options.</summary>
    Task<CommandResult> ExecuteAsync(Solution solution);
}

/// <summary>Result of executing a command. On failure, the command has already output the error message.</summary>
/// <param name="NewSolution">The transformed Solution. null on failure.</param>
/// <param name="ExitCode">Process exit code on failure.</param>
/// <param name="PendingMove">File move to perform after the changes to the Solution are applied. null if not needed.</param>
internal sealed record CommandResult(Solution? NewSolution, int ExitCode, PendingFileMove? PendingMove = null)
{
    public static CommandResult Success(Solution newSolution, PendingFileMove? pendingMove = null)
        => new(newSolution, 0, pendingMove);

    public static CommandResult Failure(int exitCode) => new(null, exitCode);
}

/// <summary>File move to perform after the changes to the Solution are applied.</summary>
/// <remarks>
/// MSBuildWorkspace cannot apply changes to document properties (folders, path) and throws NotSupportedException, so
/// the Solution is given "a state in which only the text changed", and the physical move is done separately as a file system operation.
/// SDK-style csproj files pick up files with an implicit glob, so the project file does not need editing.
/// </remarks>
internal sealed record PendingFileMove(string FromPath, string ToPath);
