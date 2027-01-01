namespace RealtimeDebugger.DevCli.SelfObserve;

/// <summary>Storage locations for self-observation (all under artifacts/self-observe/).</summary>
internal sealed class SelfObservePaths(string repositoryRoot)
{
    public string RepositoryRoot { get; } = repositoryRoot;

    public string Root { get; } = Path.Combine(repositoryRoot, "artifacts", "self-observe");

    /// <summary>The stable set.</summary>
    public string Stable => Path.Combine(Root, "stable");

    /// <summary>The commit the set was built from (also serves as the mark that the build finished).</summary>
    public string StableCommit => Path.Combine(Stable, "commit.txt");

    /// <summary>The observer debugger of the set (without the extension).</summary>
    public string ObserverApp => Path.Combine(Stable, "debugger", "RealtimeDebugger");

    /// <summary>The instrumented RTD under development (without the extension; RtdSelfObserve in src/Directory.Build.props moves the output location).</summary>
    public string LatestApp => Path.Combine(Root, "latest", "bin", "RealtimeDebugger.Hosts.App", "Debug", "net10.0", "RealtimeDebugger");

    public string Log(string name) => Path.Combine(Root, "logs", $"{name}.log");

    /// <summary>A path relative to the repository.</summary>
    public string Source(string relativePath) => Path.GetFullPath(Path.Combine(RepositoryRoot, relativePath));
}
