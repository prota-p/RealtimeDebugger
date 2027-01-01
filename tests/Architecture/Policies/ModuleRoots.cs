namespace RealtimeDebugger.Tests.Architecture.Policies;

/// <summary>Folders of the modules subject to governance (`src/&lt;Module&gt;/`). The source-scanning rules and the semantic-analysis rules use the same definition.</summary>
/// <remarks>
/// Hosts (`src/Hosts/`) are not modules, so they are not included (module-structure.md「ホスト（Hosts）」).
/// The conventions of modules (such as layer folders, role tags and ConfigureAwait) are not applied to hosts.
/// </remarks>
public static class ModuleRoots
{
    private const string HostsDirectoryName = "Hosts";

    /// <summary>Directories of the modules directly under `src/` (absolute paths). They are picked up by scanning, so a new module automatically becomes subject to governance.</summary>
    public static IEnumerable<string> Enumerate(string repositoryRoot) =>
        Directory.EnumerateDirectories(Path.Combine(repositoryRoot, "src"))
            .Where(moduleRoot => !Path.GetFileName(moduleRoot).Equals(HostsDirectoryName, StringComparison.Ordinal));

    /// <summary>Assembly name of the module (= file name of the csproj. No module changes AssemblyName). Also the root namespace of the module.</summary>
    /// <param name="moduleRoot">Absolute path of `src/&lt;Module&gt;/`.</param>
    public static string AssemblyName(string moduleRoot) =>
        Path.GetFileNameWithoutExtension(Directory.EnumerateFiles(moduleRoot, "*.csproj").Single());
}
