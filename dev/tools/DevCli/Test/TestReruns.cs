using RealtimeDebugger.DevCli.Supervision;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.DevCli.Test;

/// <summary>
/// Rerun of only the failed tests. A gauge for counting flakiness (fails the first time, passes when run once more alone) without stopping.
/// </summary>
/// <remarks>
/// Even if the rerun passes, the fact that the first run failed is not erased: the count and names are output every time, the log of the first run is kept, and the names are written to <c>flaky.tsv</c>.
/// For how to read and handle them, see docs/ja/development/testing.md「CI」.
/// </remarks>
internal static partial class TestCommand
{
    /// <summary>Runs with more failures than this are not rerun (it is not flakiness but breakage; rerunning would only spend time).</summary>
    private const int MaxRerunTests = 5;

    private const string FlakyFileName = "flaky.tsv";

    private const string RerunLogFolder = "reruns";

    /// <param name="Skipped">Reason for not rerunning (null when rerun or when not needed).</param>
    /// <param name="Flaky">Tests that failed the first time and passed on the rerun.</param>
    /// <param name="StillFailing">Tests that failed on the rerun too.</param>
    /// <param name="PassedProjects">Layers whose rerun passed entirely.</param>
    private sealed record Reruns(
        string? Skipped,
        IReadOnlyList<(string Project, string Test)> Flaky,
        IReadOnlyList<(string Project, string Test)> StillFailing,
        IReadOnlyList<string> PassedProjects)
    {
        /// <summary>The count is output every time, even if it is 0 (the same as slow waits and stalls; never turn green silently).</summary>
        public void Print(string logDirectory)
        {
            if (Skipped is not null)
            {
                Console.WriteLine($"  reruns: not tried ({Skipped})");
                return;
            }

            Console.WriteLine(Flaky.Count == 0
                ? "  reruns: 0"
                : $"  reruns: {Flaky.Count} (failed once, passed when run again alone: flaky. Read the first failure in the project's log; names are in {FlakyFileName})");
            foreach (var (project, test) in Flaky)
            {
                Console.WriteLine($"    {project}: {test}");
            }

            foreach (var (project, test) in StillFailing)
            {
                Console.WriteLine($"    failed again: {project}: {test}");
            }

            if (Flaky.Count == 0)
            {
                return;
            }

            File.WriteAllLines(Path.Combine(logDirectory, FlakyFileName), Flaky.Select(entry => $"{entry.Project}\t{entry.Test}"));
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            {
                // An annotation shown at the top of the run page, so that flakiness is seen even in a green run
                Console.WriteLine($"::warning title=Flaky tests (passed on rerun)::{string.Join("; ", Flaky.Select(entry => $"{entry.Project}: {entry.Test}"))}");
            }
        }
    }

    private static async Task<Reruns> RerunFailedAsync(
        Supervisor supervisor, string repositoryRoot, string logDirectory, IReadOnlyList<(TestProject Project, LoggedProcess Process)> failed)
    {
        var failures = failed
            .Select(entry => (entry.Project, Tests: FailedTests(LoggedProcess.ReadLines(entry.Process.LogPath))))
            .ToList();
        if (failures.Count == 0)
        {
            return new Reruns(null, [], [], []);
        }

        // For a layer whose failed test names cannot be read (it crashed or stopped partway), it is unknown what to rerun
        if (failures.FirstOrDefault(entry => entry.Tests.Count == 0).Project is { } unreadable)
        {
            return new Reruns($"{unreadable.Name} failed without naming a test", [], [], []);
        }

        var count = failures.Sum(entry => entry.Tests.Count);
        if (count > MaxRerunTests)
        {
            return new Reruns($"{count} tests failed; more than {MaxRerunTests} is not flakiness", [], [], []);
        }

        Console.WriteLine($"== rerun ({count} failed)");
        var flaky = new List<(string, string)>();
        var stillFailing = new List<(string, string)>();
        var passedProjects = new List<string>();
        foreach (var (project, tests) in failures)
        {
            // Theory tests (with arguments) are filtered by method name (all of its rows are rerun)
            var methods = tests.Select(MethodOf).Distinct(StringComparer.Ordinal).ToList();
            var startInfo = Dotnet.StartInfo(
                ["run", "--no-build", "--project", Path.Combine(repositoryRoot, project.Csproj), "--", .. methods.SelectMany(method => new[] { "-method", method })]);
            // Never overwrite the log of the first run (<layer>.log). The folder is separate so that it does not mix into the place that counts the layer logs (the elapsed-time history)
            Directory.CreateDirectory(Path.Combine(logDirectory, RerunLogFolder));
            var rerun = supervisor.Start($"{project.Name}.rerun", startInfo, Path.Combine(logDirectory, RerunLogFolder, $"{project.Name}.log"));
            var exitCode = await rerun.WaitForExitAsync(supervisor.StopRequested);

            var failedAgain = FailedTests(LoggedProcess.ReadLines(rerun.LogPath));
            if (exitCode == 0)
            {
                passedProjects.Add(project.Name);
            }
            else if (failedAgain.Count == 0)
            {
                // The rerun ended without producing results: none of them can be said to have passed
                failedAgain = tests;
            }

            var againMethods = failedAgain.Select(MethodOf).ToHashSet(StringComparer.Ordinal);
            foreach (var test in tests)
            {
                (againMethods.Contains(MethodOf(test)) ? stillFailing : flaky).Add((project.Name, test));
            }
        }

        return new Reruns(null, flaky, stillFailing, passedProjects);
    }

    /// <summary>Names of the failed tests, from the "name [FAIL]" lines of the log (as is if they have arguments).</summary>
    private static IReadOnlyList<string> FailedTests(IEnumerable<string> logLines) =>
        [.. logLines
            .Where(line => line.TrimEnd().EndsWith(FailMark, StringComparison.Ordinal))
            .Select(line => line.Trim()[..^FailMark.Length].TrimEnd())
            .Distinct(StringComparer.Ordinal)];

    private static string MethodOf(string test) => test.IndexOf('(') is var open and >= 0 ? test[..open] : test;

    private const string FailMark = "[FAIL]";
}
