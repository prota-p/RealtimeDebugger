using RealtimeDebugger.Instrumentation.Config;

namespace RealtimeDebugger.Tests.Harness.Unity;

/// <summary>Runs the Player built by the harness (<see cref="UnityBatch.BuildPlayerAsync"/>) without a window.</summary>
public sealed class UnityPlayerProcess : IAsyncDisposable
{
    private readonly UnityProcess _player;

    private UnityPlayerProcess(UnityProcess player)
    {
        _player = player;
    }

    public int ProcessId => _player.Id;

    public string LogPath => _player.LogPath;

    public bool HasExited => _player.HasExited;

    /// <param name="observationUrl">Where the instrumentation runtime connects (<c>ws://localhost:{port}/ws</c>).</param>
    public static UnityPlayerProcess Start(UnityProject project, UnityBackend backend, string observationUrl)
    {
        var executablePath = project.PlayerExecutablePath(backend);
        if (!File.Exists(executablePath))
        {
            throw new FileNotFoundException($"The {backend} Player is not built: {executablePath}. Build it with UnityBatch.BuildPlayerAsync first.");
        }

        return new UnityPlayerProcess(UnityProcess.Start(
            executablePath,
            ["-batchmode", "-nographics"],
            new Dictionary<string, string>
            {
                [ObservationChannelOptions.ServerUrlEnvironmentVariable] = observationUrl,
                [UnityProject.TargetFrameRateEnvironmentVariable] = UnityProject.TargetFrameRate.ToString(),
            },
            project.LogPath("player-" + UnityProject.BackendArgument(backend))));
    }

    public ValueTask DisposeAsync()
    {
        _player.Dispose();
        return ValueTask.CompletedTask;
    }
}
