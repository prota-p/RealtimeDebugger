namespace RealtimeDebugger.Transformation.Public;

/// <summary>Instrumentation request for one intermediate build output (DLL + PDB on disk). Passed from the MSBuild targets through the CLI.</summary>
/// <remarks>The DLL and PDB are replaced in place (the Map and the source of that time are embedded).</remarks>
/// <param name="AssemblyPath">DLL of the intermediate output from the compiler (under obj. Before the copy to bin).</param>
/// <param name="PdbPath">Corresponding portable PDB. Not instrumented if it is absent or not portable (DebugType is embedded / none / the Windows PDB of full).</param>
/// <param name="RuntimeAssemblyPath">DLL that the injected calls go to (Instrumentation runtime).</param>
/// <param name="ReferenceListPath">List of the reference assemblies of the compilation (one path per line).</param>
/// <param name="ProjectDirectory">Root of the documents to instrument.</param>
/// <param name="ExcludedDirectories">Folders of documents not to instrument (obj / bin).</param>
/// <param name="ProjectName">Project name recorded in the Map.</param>
/// <param name="StableKeySuffix">Segment added to the end of ProjectStableKey. The assembly name in Unity (because multiple assemblies have the same project directory). None in MSBuild.</param>
/// <param name="EmbedSourceSnapshot">Whether to embed the build snapshot in the DLL (<c>RtdbEmbedSourceSnapshot</c> of MSBuild).</param>
/// <param name="ExecutionNodes">Whether to insert Execution Node wraps.</param>
/// <param name="BuildId">BuildId recorded in the Map. A new one is created when absent. Fixing it makes the output reproducible byte for byte (the two builds of the rewriter are compared this way).</param>
public sealed record BuildOutputInstrumentationRequest(
    string AssemblyPath,
    string PdbPath,
    string RuntimeAssemblyPath,
    string ReferenceListPath,
    string ProjectDirectory,
    IReadOnlyList<string> ExcludedDirectories,
    string ProjectName,
    string? StableKeySuffix = null,
    bool EmbedSourceSnapshot = true,
    bool ExecutionNodes = true,
    Guid? BuildId = null);
