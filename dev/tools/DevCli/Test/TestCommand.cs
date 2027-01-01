using System.Globalization;
using System.Text.RegularExpressions;
using RealtimeDebugger.DevCli.Supervision;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.DevCli.Test;

/// <summary>
/// <c>test</c>: builds the solution once, runs the test projects in parallel, and writes the logs to files.
/// </summary>
/// <remarks>
/// For tests, project = layer (tests/Unit, Integration, Browser, RealEnvironment, Benchmarks, Architecture, Platforms/&lt;OS&gt;).
/// Projects do not share ports with each other (TestPorts in tests/Harness holds the ports of the integration tests), so they may run in parallel.
/// The output does not go to the screen but to artifacts/test-logs/&lt;project&gt;.log, and only the counts and the names of the failed tests are output at the end.
/// </remarks>
internal static partial class TestCommand
{
    /// <param name="UnitArguments">Arguments to add with --unit. If null, it does not run with --unit.</param>
    /// <param name="StartsProcesses">
    /// A layer whose tests start other processes (debuggee, browser). On a runner with few CPUs, it is not overlapped with other layers (<see cref="StagesOf"/>).
    /// </param>
    private sealed record TestProject(string Name, string Csproj, string[]? UnitArguments, bool WindowsOnly = false, bool StartsProcesses = false);

    /// <summary>
    /// If fewer CPUs than this are usable, the layers run split into stages instead of overlapped. Overlapping all layers on a 2-CPU runner delays process startup and
    /// browser loading on the order of 10 seconds, past the wait limits (the runners for private repositories on GitHub have 2 CPUs).
    /// </summary>
    private const int CpusForParallelProjects = 4;

    private static readonly TestProject[] Projects =
    [
        new("Unit", "tests/Unit/RealtimeDebugger.Tests.Unit.csproj", []),
        new("Architecture", "tests/Architecture/RealtimeDebugger.Tests.Architecture.csproj", []),
        new("Platforms.Windows", "tests/Platforms/Windows/RealtimeDebugger.Tests.Platforms.Windows.csproj", ["-trait-", "Category=Integration"], WindowsOnly: true),
        new("Integration", "tests/Integration/RealtimeDebugger.Tests.Integration.csproj", null, StartsProcesses: true),
        new("Browser", "tests/Browser/RealtimeDebugger.Tests.Browser.csproj", null, StartsProcesses: true),
        new("RealEnvironment", "tests/RealEnvironment/RealtimeDebugger.Tests.RealEnvironment.csproj", null),
        new("Benchmarks", "tests/Benchmarks/RealtimeDebugger.Tests.Benchmarks.csproj", null),
    ];

    /// <summary>
    /// Entry point for the setup that keeps the work records in a separate repository. The records are put in <c>records/</c> in the working tree (ignored by git), and
    /// if there is a test project in this folder inside it, it is built after the solution and run together with the other layers (also with --unit).
    /// The records side holds the contents (what to check); this side knows only the location.
    /// </summary>
    private const string RecordsTestsFolder = "records/governance";

    private const int SlowWaitsShown = 5;

    /// <summary>All the layers to run (the list, and the tests on the records side if there are any).</summary>
    private static IReadOnlyList<TestProject> ProjectsOf(string repositoryRoot)
    {
        var folder = Path.Combine(repositoryRoot, RecordsTestsFolder);
        if (!Directory.Exists(folder))
        {
            return Projects;
        }

        return [.. Projects, .. Directory.EnumerateFiles(folder, "*.csproj")
            .Order(StringComparer.Ordinal)
            .Select(path => new TestProject($"Records.{Path.GetFileNameWithoutExtension(path)}", Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/'), []))];
    }

    public static async Task<int> RunAsync(string repositoryRoot, string[] args)
    {
        if (TestOptions.Parse(args) is not { } options)
        {
            return 2;
        }

        var projects = ProjectsOf(repositoryRoot);
        if (options.Only?.FirstOrDefault(name => projects.All(project => project.Name != name)) is { } unknown)
        {
            Console.Error.WriteLine($"unknown project for --only: {unknown} (one of {string.Join(", ", projects.Select(project => project.Name))})");
            return 2;
        }

        // The list is written by hand, so stop at startup if a test project was forgotten; otherwise it would silently never run.
        var unlisted = UnlistedTestProjects(repositoryRoot);
        if (unlisted.Count > 0)
        {
            foreach (var csproj in unlisted)
            {
                Console.Error.WriteLine($"test project not in the list: {csproj}");
            }

            Console.Error.WriteLine("add it to Projects in dev/tools/DevCli/Test/TestCommand.cs (tests did not run)");
            return 1;
        }

        var artifacts = Path.Combine(repositoryRoot, "artifacts");
        if (Supervisor.IsRunning(Path.Combine(artifacts, "run-debugger")))
        {
            // The debugger runs from the same output location as the solution build, so the build would fail with MSB3027.
            Console.Error.WriteLine("the debugger started by 'dotnet dev.cs debugger' is running; stop it first ('dotnet dev.cs debugger --stop')");
            return 1;
        }

        var stateDirectory = Path.Combine(artifacts, "run-tests");
        if (Supervisor.IsRunning(stateDirectory))
        {
            Console.Error.WriteLine("another 'dotnet dev.cs test' is running (it shares the build output and artifacts/test-logs)");
            return 1;
        }

        // Close test processes that the previous run left behind through a forced termination.
        Supervisor.CloseRecorded(stateDirectory);

        var logsRoot = Path.Combine(artifacts, "test-logs");
        Folders.Delete(logsRoot);
        Directory.CreateDirectory(logsRoot);

        await using var supervisor = new Supervisor(stateDirectory);
        try
        {
            if (!options.SkipBuild && !await BuildAsync(supervisor, repositoryRoot, logsRoot, projects))
            {
                return 1;
            }

            // The CPU restriction and the load apply only after the build (slowing down the build does not help reproduction).
            using var pressure = TestPressure.Apply(options.Cores, options.Load);
            if (pressure is null)
            {
                return 2;
            }

            if (options.Repeat == 1)
            {
                Console.WriteLine("== run");
                return await RunOnceAsync(supervisor, repositoryRoot, projects, options, logsRoot) ? 0 : 1;
            }

            var failedRuns = new List<int>();
            for (var n = 1; n <= options.Repeat; n++)
            {
                Console.WriteLine($"== run {n}/{options.Repeat}");
                if (!await RunOnceAsync(supervisor, repositoryRoot, projects, options, Path.Combine(logsRoot, $"run-{n}")))
                {
                    failedRuns.Add(n);
                }
            }

            Console.WriteLine("== repeat");
            Console.WriteLine($"  green: {options.Repeat - failedRuns.Count}/{options.Repeat}");
            if (failedRuns.Count > 0)
            {
                Console.WriteLine($"  failed runs: {string.Join(' ', failedRuns)}");
            }

            return failedRuns.Count == 0 ? 0 : 1;
        }
        catch (OperationCanceledException) when (supervisor.StopRequested.IsCancellationRequested)
        {
            Console.WriteLine("== stopped");
            return 1;
        }
    }

    private static async Task<bool> BuildAsync(Supervisor supervisor, string repositoryRoot, string logsRoot, IReadOnlyList<TestProject> projects)
    {
        Console.WriteLine("== build");
        List<string> arguments = ["build", Path.Combine(repositoryRoot, "RealtimeDebugger.slnx")];
        if (!OperatingSystem.IsWindows())
        {
            // There are net10.0-windows projects
            arguments.Add("-p:EnableWindowsTargeting=true");
        }

        var buildLog = Path.Combine(logsRoot, "build.log");
        var build = supervisor.Start("build", Dotnet.StartInfo([.. arguments]), buildLog);
        if (await build.WaitForExitAsync(supervisor.StopRequested) != 0)
        {
            Console.Error.WriteLine($"build failed: {buildLog}");
            return false;
        }

        // The layers outside the list (the tests on the records side) are not in the solution, so build them afterwards one by one.
        foreach (var project in projects.Except(Projects))
        {
            var log = Path.Combine(logsRoot, $"build-{project.Name}.log");
            var extra = supervisor.Start($"build {project.Name}", Dotnet.StartInfo(["build", Path.Combine(repositoryRoot, project.Csproj)]), log);
            if (await extra.WaitForExitAsync(supervisor.StopRequested) != 0)
            {
                Console.Error.WriteLine($"build failed: {log}");
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Splits the layers to run into units that run at the same time (stages). With enough CPUs, all are in 1 stage; otherwise, each layer that starts processes gets its own stage.
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<string>> StagesOf(IReadOnlyList<(string Name, bool StartsProcesses)> projects, int usableCpus)
    {
        if (usableCpus >= CpusForParallelProjects)
        {
            return [[.. projects.Select(project => project.Name)]];
        }

        List<IReadOnlyList<string>> stages = [];
        if (projects.Where(project => !project.StartsProcesses).Select(project => project.Name).ToList() is { Count: > 0 } light)
        {
            stages.Add(light);
        }

        stages.AddRange(projects.Where(project => project.StartsProcesses).Select(project => (IReadOnlyList<string>)[project.Name]));
        return stages;
    }

    /// <summary>Runs the test projects once through (in parallel within a stage; the stages in order) and outputs the results. true if everything passed.</summary>
    private static async Task<bool> RunOnceAsync(Supervisor supervisor, string repositoryRoot, IReadOnlyList<TestProject> projects, TestOptions options,
        string logDirectory)
    {
        Directory.CreateDirectory(logDirectory);

        var selected = projects
            .Where(project => !project.WindowsOnly || OperatingSystem.IsWindows())
            .Where(project => !options.Unit || project.UnitArguments is not null)
            .Where(project => options.Only is not { } only || only.Contains(project.Name))
            .ToList();

        var usableCpus = Math.Min(options.Cores ?? int.MaxValue, Environment.ProcessorCount);
        var stages = StagesOf([.. selected.Select(project => (project.Name, project.StartsProcesses))], usableCpus);
        if (stages.Count > 1)
        {
            // Do not stay silent about splitting into stages (it explains why the elapsed time differs from the usual parallel runs).
            Console.WriteLine($"  stages: {string.Join(" -> ", stages.Select(stage => string.Join("+", stage)))} ({usableCpus} cpus; projects run together from {CpusForParallelProjects})");
        }

        var running = new List<(TestProject Project, LoggedProcess Process)>();
        var failedProjects = new HashSet<string>();
        foreach (var stage in stages)
        {
            var started = new List<LoggedProcess>();
            foreach (var project in selected.Where(project => stage.Contains(project.Name)))
            {
                string[] testArguments = options.Unit ? project.UnitArguments ?? [] : [];

                // -xml is the source of the elapsed time per test (the "slowest tests" in the history).
                var startInfo = Dotnet.StartInfo(
                    ["run", "--no-build", "--project", Path.Combine(repositoryRoot, project.Csproj), "--", .. testArguments, "-xml", Path.Combine(logDirectory, $"{project.Name}.xml")]);
                // Where waits that were slow but passed are recorded (SlowWaits in tests/Harness). Separate per project so that parallel writes do not mix.
                startInfo.Environment["RTD_SLOW_WAIT_LOG"] = Path.Combine(logDirectory, $"slow-waits-{project.Name}.log");
                // Where stalls of the test process are recorded (ProcessStallWatch in tests/Harness).
                startInfo.Environment["RTD_STALL_LOG"] = Path.Combine(logDirectory, $"stalls-{project.Name}.log");
                var process = supervisor.Start(project.Name, startInfo, Path.Combine(logDirectory, $"{project.Name}.log"));
                running.Add((project, process));
                started.Add(process);
            }

            foreach (var (project, process) in running.Where(entry => started.Contains(entry.Process)))
            {
                if (await process.WaitForExitAsync(supervisor.StopRequested) != 0)
                {
                    failedProjects.Add(project.Name);
                }
            }
        }

        // Rerun only the failed tests, only once, after all layers have finished (only in full test runs). Layers that pass are no longer treated as failed.
        var reruns = options.RerunsFailures
            ? await RerunFailedAsync(supervisor, repositoryRoot, logDirectory, [.. running.Where(entry => failedProjects.Contains(entry.Project.Name))])
            : null;
        failedProjects.ExceptWith(reruns?.PassedProjects ?? []);
        var passed = failedProjects.Count == 0;

        Console.WriteLine("== result");
        var total = 0;
        foreach (var (project, process) in running)
        {
            var lines = LoggedProcess.ReadLines(process.LogPath);
            if (lines.LastOrDefault(line => line.Contains("Total:", StringComparison.Ordinal)) is not { } totalLine)
            {
                Console.WriteLine($"  {project.Name}: no result (see {process.LogPath})");
                passed = false;
                continue;
            }

            Console.WriteLine($"  {project.Name}: Total:{totalLine[(totalLine.IndexOf("Total:", StringComparison.Ordinal) + "Total:".Length)..]}");
            total += int.Parse(TotalCount().Match(totalLine).Groups[1].Value, CultureInfo.InvariantCulture);
            foreach (var failure in lines.Where(line => line.Contains("[FAIL]", StringComparison.Ordinal)))
            {
                Console.WriteLine($"    {failure}");
            }
        }

        Console.WriteLine($"  total: {total}");
        reruns?.Print(logDirectory);

        // Slow waits do not fail the tests, so output the count every time, even if it is 0, so that it is seen.
        var slowWaits = Directory.GetFiles(logDirectory, "slow-waits-*.log")
            .SelectMany(LoggedProcess.ReadLines)
            .Where(line => line.Length > 0)
            .OrderByDescending(SlowWaitSeconds)
            .ToList();
        Console.WriteLine($"  slow waits: {slowWaits.Count}");
        foreach (var line in slowWaits.Take(SlowWaitsShown))
        {
            Console.WriteLine($"    {line}");
        }

        // Stalls of the test process (1 second or more). These do not fail the tests either, so output the count every time, even if it is 0. The lines start with "12.3s<TAB>", the same as slow waits
        var stalls = Directory.GetFiles(logDirectory, "stalls-*.log")
            .SelectMany(log => LoggedProcess.ReadLines(log)
                .Where(line => line.Length > 0)
                .Select(line => $"{line}\t{Path.GetFileNameWithoutExtension(log)["stalls-".Length..]}"))
            .OrderByDescending(SlowWaitSeconds)
            .ToList();
        Console.WriteLine($"  stalls: {stalls.Count}");
        foreach (var line in stalls.Take(SlowWaitsShown))
        {
            Console.WriteLine($"    {line}");
        }

        // Compare elapsed times only when everything ran under the usual conditions (comparing with partial, CPU-restricted, or loaded runs is meaningless).
        if (options.IsComparableRun)
        {
            TestHistory.Record(logDirectory, repositoryRoot);
        }

        Console.WriteLine($"  logs: {logDirectory}");
        return passed;
    }

    /// <summary>The csproj files under tests/ that reference xunit.v3 (= runnable test projects) and are not in the list (relative to the repository).</summary>
    private static List<string> UnlistedTestProjects(string repositoryRoot)
    {
        var listed = Projects.Select(project => project.Csproj).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var testsRoot = Path.Combine(repositoryRoot, "tests");
        // OutputType=Exe cannot tell them apart (tests/Debuggees are also Exe). Libraries such as Harness do not reference xunit.v3 itself.
        return Directory.EnumerateFiles(testsRoot, "*.csproj", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/'))
            .Where(relative => !relative.Split('/').Any(segment => segment is "bin" or "obj"))
            .Where(relative => !listed.Contains(relative))
            .Where(relative => XunitV3Reference().IsMatch(File.ReadAllText(Path.Combine(repositoryRoot, relative))))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    [GeneratedRegex("""<PackageReference\s+Include="xunit\.v3"[\s/>]""")]
    private static partial Regex XunitV3Reference();

    // A slow-wait line is "12.3s<TAB>caller<TAB>the fact being waited for" (SlowWaits in tests/Harness)
    private static double SlowWaitSeconds(string line) =>
        double.TryParse(line.AsSpan(0, Math.Max(0, line.IndexOf('s'))), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ? seconds : 0;

    [GeneratedRegex(@"Total: (\d+)")]
    private static partial Regex TotalCount();
}
