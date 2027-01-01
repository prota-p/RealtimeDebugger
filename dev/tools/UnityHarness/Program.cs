using RealtimeDebugger.Tests.Harness.Unity;

if (args.Length == 0)
{
    return Usage();
}

// The default is the debugger app under development (the product's default port)
var url = Option("--url") ?? "ws://localhost:5700/ws";
var seconds = int.Parse(Option("--seconds") ?? "30");
var backend = Option("--backend") switch
{
    null or "mono" => UnityBackend.Mono,
    "il2cpp" => UnityBackend.Il2Cpp,
    var other => throw new ArgumentException($"--backend must be mono or il2cpp (was '{other}')."),
};

var project = UnityProject.Locate();

switch (args[0])
{
    case "play":
    {
        await using var editor = UnityBatch.StartPlayMode(project, url, seconds);
        Console.WriteLine($"starting Unity (log: {editor.LogPath})");
        await editor.WaitForPlayStartAsync();
        Console.WriteLine($"playing for {seconds} s, connecting to {url}");
        await editor.WaitForExitAsync();
        Console.WriteLine("done");
        break;
    }

    case "build-player":
        Console.WriteLine($"building the {backend} Player (log: {project.LogPath("build-" + UnityProject.BackendArgument(backend))})");
        await UnityBatch.BuildPlayerAsync(project, backend, instrument: !args.Contains("--no-instrument"));
        Console.WriteLine($"built {project.PlayerExecutablePath(backend)}");
        break;

    case "run-player":
    {
        await using var player = UnityPlayerProcess.Start(project, backend, url);
        Console.WriteLine($"running the {backend} Player (pid {player.ProcessId}, log: {player.LogPath}) for {seconds} s, connecting to {url}");
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        Console.WriteLine(player.HasExited ? "the Player exited early" : "done");
        break;
    }

    default:
        Console.Error.WriteLine($"unknown command: {args[0]}");
        return Usage();
}

return 0;

string? Option(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

static int Usage()
{
    Console.Error.WriteLine(
        """
        usage: UnityHarness <command> [options]
          play          [--seconds N] [--url U]                 Play in the Editor (a PlayMode test in batchmode)
          build-player  [--backend mono|il2cpp] [--no-instrument] Build the Player (instrumented by default)
          run-player    [--backend mono|il2cpp] [--seconds N] [--url U]  Run the built Player without a window
        --url defaults to the product's default debugger (ws://localhost:5700/ws). --seconds defaults to 30
        """);

    return 1;
}
