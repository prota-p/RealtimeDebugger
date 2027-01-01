using System.Globalization;

namespace RealtimeDebugger.DevCli.Soak;

/// <summary>Options of <c>soak</c>.</summary>
/// <param name="Minutes">How long to run.</param>
/// <param name="IntervalSeconds">The time from the start of one sample to the start of the next.</param>
/// <param name="Order">The order of the Trace Log while sampling (<c>tree</c> or <c>time</c>).</param>
internal sealed record SoakOptions(int Minutes, int IntervalSeconds, string Order)
{
    private static readonly string[] Orders = ["tree", "time"];

    /// <summary>If the arguments cannot be parsed, writes the reason to standard error and returns null.</summary>
    public static SoakOptions? Parse(IReadOnlyList<string> args)
    {
        var options = new SoakOptions(Minutes: 15, IntervalSeconds: 60, Order: "tree");
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--minutes" when Number(args, ++i, min: 1) is { } minutes:
                    options = options with { Minutes = minutes };
                    break;
                case "--interval" when Number(args, ++i, min: 20) is { } interval:
                    options = options with { IntervalSeconds = interval };
                    break;
                case "--order" when i + 1 < args.Count && Orders.Contains(args[i + 1]):
                    options = options with { Order = args[++i] };
                    break;
                default:
                    Console.Error.WriteLine("usage: soak [--minutes N] [--interval S (20 or more)] [--order tree|time]");
                    return null;
            }
        }

        return options;
    }

    private static int? Number(IReadOnlyList<string> args, int index, int min) =>
        index < args.Count && int.TryParse(args[index], NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= min ? value : null;
}
