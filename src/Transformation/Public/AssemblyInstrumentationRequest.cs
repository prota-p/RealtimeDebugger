namespace RealtimeDebugger.Transformation.Public;

/// <summary>Instrumentation request for one compiled assembly (input of the IL engine).</summary>
/// <remarks>The DLL and PDB are received as byte arrays (from MSBuild by reading the files, from the ILPostProcessor of Unity passed as is).</remarks>
/// <param name="AssemblyImage">DLL output by the compiler.</param>
/// <param name="PdbImage">Corresponding portable PDB.</param>
/// <param name="RuntimeAssemblyPath">DLL that the injected calls go to (Instrumentation runtime).</param>
/// <param name="ReferencePaths">Reference assemblies of the compilation (used to check byref-like and to resolve types when rewriting).</param>
/// <param name="ProjectDirectory">Root of the documents to instrument. Only the source under it is instrumented.</param>
/// <param name="ExcludedDirectories">Folders of documents not to instrument (obj / bin. Generated code goes there).</param>
/// <param name="ProjectName">Project name recorded in the Map.</param>
/// <param name="ProjectStableKey">Stable key recorded in the Map (empty if there is no `.rtd/`).</param>
/// <param name="EmbedSourceSnapshot">Whether to embed the build snapshot (source of that time) in the DLL. Even if turned off, the Map is embedded.</param>
/// <param name="ExecutionNodes">Whether to insert Execution Node wraps.</param>
/// <param name="BuildId">BuildId recorded in the Map. A new one is created when absent.</param>
public sealed record AssemblyInstrumentationRequest(
    byte[] AssemblyImage,
    byte[] PdbImage,
    string RuntimeAssemblyPath,
    IReadOnlyList<string> ReferencePaths,
    string ProjectDirectory,
    IReadOnlyList<string> ExcludedDirectories,
    string ProjectName,
    string ProjectStableKey,
    bool EmbedSourceSnapshot = true,
    bool ExecutionNodes = true,
    Guid? BuildId = null);
