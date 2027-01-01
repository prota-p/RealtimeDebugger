using RealtimeDebugger.Instrumentation.Config;

namespace RealtimeDebugger.Tests.Harness.Unity;

/// <summary>
/// Runs the Unity Editor in batchmode (enters Play through a PlayMode test, or builds the Player).
/// </summary>
/// <remarks>
/// If an Editor has the same project open, Unity itself stops within 1 second. The launcher does not check by itself;
/// it throws with the output of Unity at that time as the reason (<see cref="UnityProcess.ThrowIfFailed"/>).
/// </remarks>
public static class UnityBatch
{
    /// <summary>Starts the PlayMode test (<c>PlayTankScene</c>). <see cref="UnityEditorRun.WaitForPlayStartAsync"/> waits for it to enter Play.</summary>
    /// <param name="observationUrl">Where the instrumentation runtime connects (<c>ws://localhost:{port}/ws</c>).</param>
    public static UnityEditorRun StartPlayMode(UnityProject project, string observationUrl, int seconds)
    {
        var editor = StartEditor(project, project.LogPath("play"),
            ["-nographics", "-runTests", "-testPlatform", "PlayMode", "-testResults", Path.ChangeExtension(project.LogPath("play-results"), ".xml")],
            new Dictionary<string, string>
            {
                [ObservationChannelOptions.ServerUrlEnvironmentVariable] = observationUrl,
                [UnityProject.PlaySecondsEnvironmentVariable] = seconds.ToString(),
                [UnityProject.TargetFrameRateEnvironmentVariable] = UnityProject.TargetFrameRate.ToString(),
            });
        return new UnityEditorRun(editor);
    }

    /// <summary>Builds the Player and waits until it finishes (<c>HarnessPlayerBuild</c>). The output is <see cref="UnityProject.PlayerExecutablePath"/>.</summary>
    /// <param name="instrument">Opts in to instrumentation (<c>RTD_INSTRUMENT_PLAYER</c>).</param>
    public static async Task BuildPlayerAsync(UnityProject project, UnityBackend backend, bool instrument, CancellationToken ct = default)
    {
        using var editor = StartEditor(project, project.LogPath("build-" + UnityProject.BackendArgument(backend)),
            [
                "-quit", "-executeMethod", "UnityDebuggeeEditor.HarnessPlayerBuild.Build",
                "-rtdOut", project.PlayerExecutablePath(backend),
                "-rtdBackend", UnityProject.BackendArgument(backend),
                "-rtdInstrument", instrument ? "true" : "false",
            ],
            new Dictionary<string, string>());
        await editor.WaitForExitAsync(TestTimeouts.UnityPlayerBuild, "the Player build", ct);
        editor.ThrowIfFailed("the Player build");
    }

    private static UnityProcess StartEditor(UnityProject project, string logPath, string[] arguments, IReadOnlyDictionary<string, string> environment)
        => UnityProcess.Start(
            project.EditorPath,
            ["-batchmode", "-projectPath", project.ProjectDirectory, .. arguments],
            environment,
            logPath,
            restoreSettingsOf: project.RestoresSettings ? project.ProjectDirectory : null);
}
