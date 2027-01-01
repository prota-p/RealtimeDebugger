namespace RealtimeDebugger.Dev.RefactorCli;

/// <summary>Options shared by all commands.</summary>
/// <param name="SolutionPath">Path of the solution / project to open.</param>
/// <param name="DryRun">Does not apply the changes; only reports what would change.</param>
/// <param name="ShowDiff">Shows the changes as a diff (takes effect whether or not it is a dry run).</param>
/// <param name="Verify">Compares the compilation diagnostics before and after applying, and aborts applying if there are new errors.</param>
/// <param name="AllowBaselineErrors">Proceeds with knowledge of the errors that already exist before applying.</param>
/// <remarks>
/// <see cref="Verify"/> is ON by default. Roslyn's reference updates miss some (`move` silently dropped 6 of 60 files),
/// and the tool cannot fully prevent it, so detection is on the safe side by default. Only when turning it off with knowledge of the slowness,
/// specify --no-verify explicitly.
/// </remarks>
internal sealed record CommonOptions(string SolutionPath, bool DryRun, bool ShowDiff, bool Verify, bool AllowBaselineErrors)
{
    /// <summary>Extracts the common options and returns the rest as command-specific options.</summary>
    /// <remarks>
    /// Unknown options are not rejected here but passed on as command-specific options
    /// (because only the command knows which options are valid).
    /// </remarks>
    /// <returns>If there is no --solution, Options is null.</returns>
    public static (CommonOptions? Options, IReadOnlyList<string> CommandArgs) Extract(ReadOnlySpan<string> args)
    {
        string? solutionPath = null;
        var dryRun = false;
        var showDiff = false;
        var verify = true;
        var allowBaselineErrors = false;
        var commandArgs = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--solution" when i + 1 < args.Length:
                    solutionPath = args[++i];
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--show-diff":
                    showDiff = true;
                    break;
                case "--verify":
                    // The same meaning as the default. Accepted so that it can be explicit
                    verify = true;
                    break;
                case "--no-verify":
                    verify = false;
                    break;
                case "--allow-baseline-errors":
                    allowBaselineErrors = true;
                    break;
                default:
                    commandArgs.Add(args[i]);
                    break;
            }
        }

        if (solutionPath == null)
        {
            Console.Error.WriteLine("--solution is required.");
            return (null, commandArgs);
        }

        return (new CommonOptions(solutionPath, dryRun, showDiff, verify, allowBaselineErrors), commandArgs);
    }
}
