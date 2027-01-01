namespace RealtimeDebugger.DevCli.SelfObserve;

/// <summary>Subcommands and options of <c>self-observe</c>.</summary>
internal sealed record SelfObserveOptions(string Command, bool RefreshStable, bool Headless, bool ObserverUi, bool NoDebuggee)
{
    // Subcommand → options it accepts
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["build"] = ["--refresh-stable"],
        ["up"] = ["--headless", "--observer-ui", "--no-debuggee"],
        ["down"] = [],
    };

    /// <summary>If the arguments cannot be parsed, writes the reason to standard error and returns null.</summary>
    public static SelfObserveOptions? Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || !Allowed.TryGetValue(args[0], out var allowed))
        {
            Console.Error.WriteLine("usage: dotnet dev.cs self-observe build [--refresh-stable] | up [--headless] [--observer-ui] [--no-debuggee] | down");
            return null;
        }

        if (args.Skip(1).FirstOrDefault(arg => !allowed.Contains(arg)) is { } unknown)
        {
            Console.Error.WriteLine($"unknown option for '{args[0]}': {unknown}");
            return null;
        }

        return new SelfObserveOptions(
            Command: args[0],
            RefreshStable: args.Contains("--refresh-stable"),
            Headless: args.Contains("--headless"),
            ObserverUi: args.Contains("--observer-ui"),
            NoDebuggee: args.Contains("--no-debuggee"));
    }
}
