namespace RealtimeDebugger.Tests.Harness.Unity;

/// <summary>The scripting backend of the Player.</summary>
public enum UnityBackend
{
    Mono,
    Il2Cpp,
}

/// <summary>
/// The location of the Unity project that the real-environment tests run (<c>dev/unity/UnityDebuggee</c>), the Unity executable, and the folder of the logs.
/// </summary>
public sealed class UnityProject
{
    /// <summary>The environment variable that points to the Unity executable (<c>Unity.exe</c>). If absent, it is looked up from the default path of Unity Hub.</summary>
    public const string EditorPathEnvironmentVariable = "RTD_UNITY_EDITOR";

    /// <summary>The number of seconds the PlayMode test stays in Play (<c>Assets/Tests/PlayMode/PlayTankScene.cs</c>).</summary>
    public const string PlaySecondsEnvironmentVariable = "RTD_PLAY_SECONDS";

    /// <summary>The frame rate of Play in the Editor and of the Player (<c>Assets/Harness/HarnessFrameRate.cs</c>).</summary>
    public const string TargetFrameRateEnvironmentVariable = "RTD_TARGET_FRAME_RATE";

    /// <summary>With <c>-nographics</c> it runs without limit, so it is fixed to a value close to a real device.</summary>
    public const int TargetFrameRate = 60;

    /// <summary>The user's assembly that is instrumented (<c>Assets/Scripts/</c>).</summary>
    public const string GameAssemblyName = "Assembly-CSharp";

    private const string ProjectRelativePath = "dev/unity/UnityDebuggee";
    private const string HubEditorRoot = @"C:\Program Files\Unity\Hub\Editor";

    private UnityProject(string repositoryRoot, string projectDirectory, string logDirectory, string editorPath, bool restoresSettings)
    {
        RepositoryRoot = repositoryRoot;
        ProjectDirectory = projectDirectory;
        LogDirectory = logDirectory;
        EditorPath = editorPath;
        RestoresSettings = restoresSettings;
    }

    public string RepositoryRoot { get; }

    public string ProjectDirectory { get; }

    /// <summary>Whether to restore the settings files after running the Editor (only for UnityDebuggee, which is managed in git; throwaway projects are not restored).</summary>
    public bool RestoresSettings { get; }

    public string EditorPath { get; }

    /// <summary>The folder of the logs of Unity and the Player (not managed in git). One file per kind, overwritten on every run.</summary>
    public string LogDirectory { get; }

    /// <summary>The <c>ProjectStableKey</c> registered in the debugger (the key of the root of the Unity project + the assembly name).</summary>
    public static string GameProjectStableKey => ProjectRelativePath + "/" + GameAssemblyName;

    public static UnityProject Locate()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "RealtimeDebugger.slnx")))
            {
                var projectDirectory = Path.GetFullPath(Path.Combine(directory.FullName, ProjectRelativePath));
                return new UnityProject(
                    directory.FullName, projectDirectory, Path.Combine(directory.FullName, "artifacts", "unity"), ResolveEditorPath(projectDirectory), restoresSettings: true);
            }
        }

        throw new InvalidOperationException("Solution root not found.");
    }

    /// <summary>
    /// A throwaway Unity project outside the repository. Uses the same version of the Editor as UnityDebuggee, and separates the logs into the folder <paramref name="logName"/>.
    /// </summary>
    public UnityProject ForThrowawayProject(string projectDirectory, string logName)
        => new(RepositoryRoot, projectDirectory, Path.Combine(LogDirectory, logName), EditorPath, restoresSettings: false);

    /// <summary>Where the harness builds the Player (<c>Builds/</c> is not managed in git).</summary>
    public string PlayerExecutablePath(UnityBackend backend)
        => Path.Combine(ProjectDirectory, "Builds", "harness-" + BackendArgument(backend), "UnityDebuggee.exe");

    public string LogPath(string kind)
    {
        Directory.CreateDirectory(LogDirectory);
        return Path.Combine(LogDirectory, kind + ".log");
    }

    /// <summary>The value of <c>-rtdBackend</c> of the build script (<c>HarnessPlayerBuild</c>).</summary>
    public static string BackendArgument(UnityBackend backend) => backend == UnityBackend.Il2Cpp ? "il2cpp" : "mono";

    private static string ResolveEditorPath(string projectDirectory)
    {
        if (Environment.GetEnvironmentVariable(EditorPathEnvironmentVariable) is { Length: > 0 } configured)
        {
            return File.Exists(configured)
                ? configured
                : throw new FileNotFoundException($"{EditorPathEnvironmentVariable} points to a missing file: {configured}");
        }

        var versionFile = Path.Combine(projectDirectory, "ProjectSettings", "ProjectVersion.txt");
        var version = File.ReadLines(versionFile)
            .Select(line => line.Split(':', 2))
            .Where(parts => parts.Length == 2 && parts[0].Trim() == "m_EditorVersion")
            .Select(parts => parts[1].Trim())
            .FirstOrDefault()
            ?? throw new InvalidOperationException($"m_EditorVersion not found in {versionFile}");

        var editorPath = Path.Combine(HubEditorRoot, version, "Editor", "Unity.exe");
        return File.Exists(editorPath)
            ? editorPath
            : throw new FileNotFoundException(
                $"Unity {version} is not installed at {editorPath}. Install it with Unity Hub, or set {EditorPathEnvironmentVariable}.");
    }
}
