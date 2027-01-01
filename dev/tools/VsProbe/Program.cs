using RealtimeDebugger.VsProbe;

const string Usage =
    """
    usage: VsProbe <command> [options]
      launch   [--file <sln|slnx|csproj|cs>] [--suffix RtdProbe] [--devenv <path>]   start Visual Studio and print its pid
      kill     --pid <pid>
      windows  --pid <pid>
      resize   --pid <pid> --w <width> --h <height> [--x 0] [--y 0] [--window <title part>]
      front    --pid <pid>
      close    --any <title part>
      shot     --out <png> (--pid <pid> [--window <title part>] [--popups] | --any <title part>)

      tree     --pid <pid> [--window <title part>] [--depth 8] [--out <txt>]
      wait     --pid <pid> <element> [--gone] [--timeout 60]
      invoke | click | expand | collapse   --pid <pid> <element>
      settext  --pid <pid> <element> --text <text>
      keys     --pid <pid> [--text <text>] [--alt <letter>] [--vk 0D,1B] [--focus]

      open     --pid <pid> --file <path>
      startup  --pid <pid> --project <name>
      config   --pid <pid>
      output   --pid <pid> [--pane <name part>] [--out <file>]
      debug    start|stop|break|continue|stepover|stepinto --pid <pid>
      bp       --pid <pid> --file <path> --line <n> [--cond <expression>]
      eval     --pid <pid> --expr <expression>
      code     --pid <pid> --file <path> (--text <text> | --from <file>)
      caret    --pid <pid> --line <n> --col <n>
      dte      --pid <pid> --cmd <command name> [--arg <argument>]
      cmds     --pid <pid> [--like <name part>]

    <element>: one or more of --name, --id, --class, --type <ControlType>, and optionally --window <title part>, --index <n>
    """;

var commands = new Dictionary<string, Action<CommandOptions>>(StringComparer.Ordinal)
{
    ["launch"] = VisualStudioProcess.Launch,
    ["kill"] = VisualStudioProcess.Kill,
    ["windows"] = WindowCommands.List,
    ["resize"] = WindowCommands.Resize,
    ["front"] = WindowCommands.BringToFront,
    ["close"] = WindowCommands.Close,
    ["keys"] = WindowCommands.SendKeys,
    ["shot"] = WindowCapture.Shot,
    ["tree"] = UiElements.PrintTree,
    ["wait"] = UiElements.Wait,
    ["invoke"] = UiElements.Invoke,
    ["click"] = UiElements.Click,
    ["expand"] = UiElements.Expand,
    ["collapse"] = UiElements.Collapse,
    ["settext"] = UiElements.SetText,
    ["open"] = DteCommands.Open,
    ["startup"] = DteCommands.SetStartupProject,
    ["config"] = DteCommands.PrintConfigurations,
    ["output"] = DteCommands.PrintOutput,
    ["debug"] = DteCommands.Debug,
    ["bp"] = DteCommands.AddBreakpoint,
    ["eval"] = DteCommands.Evaluate,
    ["code"] = DteCommands.ReplaceCode,
    ["caret"] = DteCommands.MoveCaret,
    ["dte"] = DteCommands.Execute,
    ["cmds"] = DteCommands.ListCommands,
};

if (args.Length == 0 || args[0] is "help" or "--help")
{
    Console.WriteLine(Usage);
    return 0;
}

if (!commands.TryGetValue(args[0], out var command))
{
    Console.Error.WriteLine($"unknown command: {args[0]}");
    Console.Error.WriteLine(Usage);
    return 2;
}

// Without this, a scaled display reports windows smaller than they are, and captures are cut off
NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.PerMonitorAwareV2);

var options = CommandOptions.Parse(args[1..]);
try
{
    BusyRetry.Run(() => command(options));
    return 0;
}
catch (UsageException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"{ex.GetType().Name} (0x{ex.HResult:X8}): {ex.Message}");
    return 1;
}
