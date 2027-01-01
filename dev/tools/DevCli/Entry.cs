using RealtimeDebugger.DevCli.Css;
using RealtimeDebugger.DevCli.Debugger;
using RealtimeDebugger.DevCli.Docs;
using RealtimeDebugger.DevCli.Pack;
using RealtimeDebugger.DevCli.Rehearse;
using RealtimeDebugger.DevCli.SelfObserve;
using RealtimeDebugger.DevCli.Soak;
using RealtimeDebugger.DevCli.Test;
using RealtimeDebugger.DevCli.Unity;

namespace RealtimeDebugger.DevCli;

/// <summary>Entry point for development: dispatches the subcommands.</summary>
public static class Entry
{
    private const string Usage =
        """
        usage: dotnet dev.cs <command> [options]

        dotnet run takes its own options (--help, --no-build, -v, -c, ...) even after <command>, so the
        commands avoid those names. This help is 'dotnet dev.cs' or 'dotnet dev.cs help'.

        commands:
          test [--unit] [--repeat N] [--skip-build] [--only P,...] [--cores N] [--load N]
                                  build the solution once and run the test projects in parallel (logs: artifacts/test-logs)
                                  --unit: unit / architecture only; --repeat N: run N times on one build (flaky check)
                                  --only: these projects only (e.g. Integration,Browser); --cores N / --load N: run on N CPUs /
                                  with N spinning threads, like a slow CI runner (reproducing flaky tests)
          debugger [--debuggee console|blazor|load] [--cdp|--headless] [--no-launch]
                                  build and run the debugger (src/Hosts/App); stays in front, Ctrl+C stops everything
          debugger --stop         stop what the previous 'debugger' started
          soak [--minutes N] [--interval S] [--order tree|time]
                                  run the debugger with the load sample and a headless browser (default 15 min), sample the UI and the
                                  debugger every S seconds (default 60) into artifacts/soak, and fail if the UI degrades as records fill
          self-observe build [--refresh-stable]
                                  build the stable set (if missing) and the dev RTD instrumented with it
          self-observe up [--headless] [--observer-ui] [--no-debuggee]
                                  run observer -> dev RTD -> ConsoleSample; stays in front, Ctrl+C stops everything
          self-observe down       stop what 'self-observe up' started
          pack native <dir>       only compile the rewriter ahead of time for this machine into <dir> (the release workflow, one runner per OS)
          pack [--release] [--native <dir>]
                                  build the instrumentation package, the debugger tool and the Unity tarball (Release, version <released>.dev.<UTC>)
                                  into the local feed (%LOCALAPPDATA%/RealtimeDebugger/feed) and print how to use them
                                  --release: the bare released version, left in artifacts/pack/packages (the release workflow)
          unity sync              rebuild the Unity package (artifacts/unity/com.prota-p.realtimedebugger) that the Unity debuggee uses
          unity verify-signed <tgz> --version <v> --repository <url> --revision <commit>
                                  check that a tarball signed by 'upm pack' holds what 'pack' assembled, and only that,
                                  and names that version, repository and commit
          rehearse <folder> [--player <folder>] [--keep]
                                  in a fresh Windows Sandbox, install the .nupkg files in <folder> as the README says and check that
                                  a new app is observed (before a release); --player: also run an instrumented Unity Player there;
                                  --keep: leave the sandbox open to look at the screen
          csscheck [--min-shared N]
                                  report scoped CSS blocks that share N+ declarations across files (default 5; always exits 0)
          docs moved <base> [--head <commit>] [<path>...]
                                  after moving sections between documents, list only the .md lines whose count changed
                                  (base vs working tree or --head; ignores blank lines, spacing, link targets, heading level)
          docs stale              list the translations whose Japanese original changed since, or whose mark is missing or wrong
                                  (exits 1 if there is any)
          docs stamp <path>...    record in these translations that they match the current version of their originals

        other tools (dotnet run --project <path> -- --help):
          dev/tools/RefactorCli   rename / move / change-namespace with Roslyn
          dev/tools/UiProbe       read the debugger UI's DOM over CDP, measure UI performance
          dev/tools/UnityHarness  run the Unity debuggee in batchmode
          dev/tools/TestInventory list the tests by layer and feature (after a full test run)
          dev/tools/VsProbe       operate Visual Studio over DTE and UI Automation (checking the instrumentation package)
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        var repositoryRoot = RepositoryRoot.Find();
        if (repositoryRoot is null)
        {
            Console.Error.WriteLine("RealtimeDebugger.slnx not found (run from inside the repository).");
            return 2;
        }

        // Building from WSL in a working tree under /mnt/ fights the Windows build over bin / obj.
        if (OperatingSystem.IsLinux() && repositoryRoot.StartsWith("/mnt/", StringComparison.Ordinal))
        {
            Console.Error.WriteLine(
                $"The working tree is on a Windows drive ({repositoryRoot}). Building here fights the Windows build over bin/obj. " +
                "Copy the tree into the Linux file system (e.g. rsync -a --exclude bin --exclude obj <tree>/ ~/rtd/) and run there.");
            return 2;
        }

        var command = args.FirstOrDefault();
        if (command is null or HelpCommand)
        {
            Console.WriteLine(Usage);
            return 0;
        }

        if (!Handlers.TryGetValue(command, out var handler))
        {
            Console.Error.WriteLine($"unknown command: {command}");
            Console.Error.WriteLine(Usage);
            return 2;
        }

        return await handler(repositoryRoot, args[1..]);
    }

    /// <summary>Names of the subcommands (including help). A governance test checks that the subcommands written in the documents exist.</summary>
    public static IReadOnlyList<string> Commands => [.. Handlers.Keys, HelpCommand];

    private const string HelpCommand = "help";

    private static readonly Dictionary<string, Func<string, string[], Task<int>>> Handlers = new(StringComparer.Ordinal)
    {
        ["test"] = TestCommand.RunAsync,
        ["debugger"] = DebuggerCommand.RunAsync,
        ["soak"] = SoakCommand.RunAsync,
        ["self-observe"] = SelfObserveCommand.RunAsync,
        ["pack"] = PackCommand.RunAsync,
        ["unity"] = UnityCommand.RunAsync,
        ["rehearse"] = RehearseCommand.RunAsync,
        ["csscheck"] = (repositoryRoot, args) => Task.FromResult(CssCheckCommand.Run(repositoryRoot, args)),
        ["docs"] = (repositoryRoot, args) => Task.FromResult(DocsCommand.Run(repositoryRoot, args)),
    };
}
