using System.Globalization;

namespace RealtimeDebugger.DevCli.Test;

/// <summary>Options of <c>test</c>.</summary>
/// <param name="Cores">Restricts the CPUs used while the tests run to the first this many (to be closer to a slow CI runner). null for no restriction.</param>
/// <param name="Load">Number of threads to spin on the same CPUs (to be closer to a runner under load).</param>
/// <param name="Only">Layers (project names) to run. null for all.</param>
internal sealed record TestOptions(bool Unit, int Repeat, bool SkipBuild, int? Cores = null, int Load = 0, IReadOnlyList<string>? Only = null)
{
    /// <summary>Whether the elapsed time of this run can be compared with the usual full test runs (CPU-restricted, loaded, and partial runs are not compared).</summary>
    public bool IsComparableRun => !Unit && Cores is null && Load == 0 && Only is null;

    /// <summary>
    /// Whether this run reruns only the failed tests once. Only full test runs do (in partial runs during work and in runs that reproduce flakiness, a failure stays red).
    /// Runs with only the CPU restriction (<see cref="Cores"/>) are included (runs that check locally the same way of running as CI).
    /// </summary>
    public bool RerunsFailures => !Unit && Repeat == 1 && Load == 0 && Only is null;

    /// <summary>If the arguments cannot be parsed, writes the reason to standard error and returns null.</summary>
    public static TestOptions? Parse(IReadOnlyList<string> args)
    {
        var options = new TestOptions(Unit: false, Repeat: 1, SkipBuild: false);

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--unit":
                    options = options with { Unit = true };
                    break;
                case "--skip-build":
                    options = options with { SkipBuild = true };
                    break;
                case "--repeat" when TryPositive(args, i, out var repeat):
                    options = options with { Repeat = repeat };
                    i++;
                    break;
                case "--cores" when TryPositive(args, i, out var cores):
                    options = options with { Cores = cores };
                    i++;
                    break;
                case "--load" when TryPositive(args, i, out var load):
                    options = options with { Load = load };
                    i++;
                    break;
                case "--only" when i + 1 < args.Count:
                    options = options with { Only = args[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) };
                    i++;
                    break;
                case "--repeat" or "--cores" or "--load":
                    Console.Error.WriteLine($"{args[i]} needs a positive number");
                    return null;
                case "--only":
                    Console.Error.WriteLine("--only needs project names (e.g. Integration,Browser)");
                    return null;
                default:
                    Console.Error.WriteLine($"unknown option: {args[i]}");
                    return null;
            }
        }

        return options;
    }

    private static bool TryPositive(IReadOnlyList<string> args, int i, out int value)
    {
        value = 0;
        return i + 1 < args.Count && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
    }
}
