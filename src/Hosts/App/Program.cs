using RealtimeDebugger.Hosts.App;

var parsed = DebuggerCommandLine.Parse(args);
if (parsed.HelpRequested)
{
    Console.WriteLine(DebuggerCommandLine.Usage);
    return 0;
}

if (parsed.Options is not { } options)
{
    Console.Error.WriteLine(parsed.Error);
    Console.Error.WriteLine();
    Console.Error.WriteLine(DebuggerCommandLine.Usage);
    return 2;
}

return await DebuggerApp.Create(options).RunAsync();
