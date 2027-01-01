using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.DevCli.Test;

/// <summary>
/// Adds the elapsed time of one full test run to the history and outputs it side by side with the previous full run.
/// </summary>
/// <remarks>
/// The elapsed time and counts per project are read from the <c>Total: … Time: …s</c> lines of the logs, and the elapsed time per test from the results of xUnit's -xml.
/// The history is artifacts/test-history.tsv (1 line per run), and the previous elapsed times per test are in artifacts/test-history-tests.json.
/// The elapsed time of parallel runs varies by 10 to 20%, so this is only a display for noticing large changes and makes no judgment.
/// </remarks>
internal static partial class TestHistory
{
    private const int TopTests = 5;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed record ProjectTime(double Seconds, int Total, int Failed, int NotRun);

    private sealed record HistoryLine(string At, string Commit, Dictionary<string, ProjectTime> Projects);

    public static void Record(string logDirectory, string repositoryRoot)
    {
        var projects = ReadProjects(logDirectory);
        var tests = ReadTests(logDirectory);
        if (projects.Count == 0)
        {
            Console.WriteLine("  history: no result to record");
            return;
        }

        var artifacts = Path.Combine(repositoryRoot, "artifacts");
        var history = Path.Combine(artifacts, "test-history.tsv");
        var testsFile = Path.Combine(artifacts, "test-history-tests.json");
        var previous = LastLine(history);
        var previousTests = File.Exists(testsFile)
            ? JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(testsFile)) ?? []
            : [];

        // The comparison is with the full test run immediately before.
        Console.WriteLine(previous is null ? "  time (no previous run):" : $"  time (prev = {previous.At} {previous.Commit}):");
        foreach (var (name, now) in projects)
        {
            var before = previous?.Projects.GetValueOrDefault(name);
            Console.WriteLine($"    {name}: {Seconds(now.Seconds)}s" + (before is null ? "" : $" (prev {Seconds(before.Seconds)}s)"));
        }

        Console.WriteLine("  slowest tests:");
        foreach (var (name, seconds) in tests.OrderByDescending(test => test.Value).Take(TopTests))
        {
            var suffix = previousTests.TryGetValue(name, out var before) ? $" (prev {Seconds(before)}s)" : "";
            Console.WriteLine($"    {Seconds(seconds)}s{suffix}  {name}");
        }

        if (!File.Exists(history))
        {
            File.WriteAllText(history, "at\tcommit\tslowWaits\tprojects\n");
        }

        var at = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        File.AppendAllText(history, $"{at}\t{CurrentCommit(repositoryRoot)}\t{CountSlowWaits(logDirectory)}\t{JsonSerializer.Serialize(projects, Json)}\n");
        File.WriteAllText(testsFile, JsonSerializer.Serialize(tests));
    }

    private static string Seconds(double seconds) => seconds.ToString("F1", CultureInfo.InvariantCulture);

    /// <summary>Reads the last <c>Total:</c> line of each, in order of project name (the log file name).</summary>
    private static SortedDictionary<string, ProjectTime> ReadProjects(string logDirectory)
    {
        var projects = new SortedDictionary<string, ProjectTime>(StringComparer.Ordinal);
        foreach (var log in Directory.GetFiles(logDirectory, "*.log"))
        {
            var name = Path.GetFileNameWithoutExtension(log);
            if (name == "build" || name.StartsWith("slow-waits-", StringComparison.Ordinal) || name.StartsWith("stalls-", StringComparison.Ordinal))
            {
                continue;
            }

            if (TotalLine().Matches(string.Join('\n', LoggedProcess.ReadLines(log))).LastOrDefault() is { } match)
            {
                projects[name] = new ProjectTime(
                    Seconds: double.Parse(match.Groups["seconds"].Value, CultureInfo.InvariantCulture),
                    Total: int.Parse(match.Groups["total"].Value, CultureInfo.InvariantCulture),
                    Failed: int.Parse(match.Groups["failed"].Value, CultureInfo.InvariantCulture),
                    NotRun: int.Parse(match.Groups["notRun"].Value, CultureInfo.InvariantCulture));
            }
        }

        return projects;
    }

    /// <summary>Elapsed times of the tests that ran (the key is "project: test name").</summary>
    private static Dictionary<string, double> ReadTests(string logDirectory)
    {
        var tests = new Dictionary<string, double>();
        foreach (var result in Directory.GetFiles(logDirectory, "*.xml").Order(StringComparer.Ordinal))
        {
            XDocument document;
            try
            {
                document = XDocument.Load(result);
            }
            catch (System.Xml.XmlException)
            {
                // The results of a project that crashed partway can be incomplete.
                continue;
            }

            foreach (var test in document.Descendants("test"))
            {
                if ((string?)test.Attribute("result") is "NotRun" or "Skip")
                {
                    continue;
                }

                tests[$"{Path.GetFileNameWithoutExtension(result)}: {(string?)test.Attribute("name")}"] =
                    double.Parse((string?)test.Attribute("time") ?? "0", CultureInfo.InvariantCulture);
            }
        }

        return tests;
    }

    private static int CountSlowWaits(string logDirectory) =>
        Directory.GetFiles(logDirectory, "slow-waits-*.log").SelectMany(LoggedProcess.ReadLines).Count(line => line.Trim().Length > 0);

    private static HistoryLine? LastLine(string history)
    {
        if (!File.Exists(history))
        {
            return null;
        }

        var lines = File.ReadAllLines(history).Where(line => line.Trim().Length > 0).ToList();
        if (lines.Count < 2)
        {
            return null;
        }

        var fields = lines[^1].Split('\t', 4);
        return new HistoryLine(fields[0], fields[1], JsonSerializer.Deserialize<Dictionary<string, ProjectTime>>(fields[3], Json) ?? []);
    }

    private static string CurrentCommit(string repositoryRoot)
    {
        try
        {
            return Git.Output(repositoryRoot, "rev-parse", "--short", "HEAD") + (Git.IsDirty(repositoryRoot) ? "+dirty" : "");
        }
        catch (InvalidOperationException)
        {
            return "unknown";
        }
    }

    [GeneratedRegex(@"Total: (?<total>\d+), Errors: \d+, Failed: (?<failed>\d+), Skipped: \d+, Not Run: (?<notRun>\d+), Time: (?<seconds>[\d.]+)s")]
    private static partial Regex TotalLine();
}
