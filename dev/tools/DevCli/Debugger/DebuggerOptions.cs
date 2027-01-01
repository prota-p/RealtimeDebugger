namespace RealtimeDebugger.DevCli.Debugger;

/// <summary>Options of <c>debugger</c>.</summary>
internal sealed record DebuggerOptions(string? Debuggee, bool Cdp, bool Headless, bool Launch, bool Stop)
{
    /// <summary>If the arguments cannot be parsed, writes the reason to standard error and returns null.</summary>
    public static DebuggerOptions? Parse(IReadOnlyList<string> args, IEnumerable<string> debuggeeNames)
    {
        var names = string.Join(" / ", debuggeeNames);
        var options = new DebuggerOptions(Debuggee: null, Cdp: false, Headless: false, Launch: true, Stop: false);

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--cdp":
                    options = options with { Cdp = true };
                    break;
                case "--headless":
                    options = options with { Cdp = true, Headless = true };
                    break;
                case "--no-launch":
                    options = options with { Launch = false };
                    break;
                case "--stop":
                    options = options with { Stop = true };
                    break;
                case "--debuggee" when i + 1 < args.Count:
                    var name = args[++i];
                    if (!debuggeeNames.Contains(name))
                    {
                        Console.Error.WriteLine($"unknown debuggee: {name} ({names})");
                        return null;
                    }

                    options = options with { Debuggee = name };
                    break;
                case "--debuggee":
                    Console.Error.WriteLine($"--debuggee needs a name ({names})");
                    return null;
                default:
                    Console.Error.WriteLine($"unknown option: {args[i]}");
                    return null;
            }
        }

        return options;
    }
}
