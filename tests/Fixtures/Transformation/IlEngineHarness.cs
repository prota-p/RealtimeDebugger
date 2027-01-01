using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Transformation.Application;
using RealtimeDebugger.Transformation.Domain.Models.Planning;
using RealtimeDebugger.Transformation.Domain.Services;
using RealtimeDebugger.Transformation.Infrastructure.Assemblies;
using RealtimeDebugger.Transformation.Public;

namespace RealtimeDebugger.Tests.Fixtures.Transformation;

/// <summary>The compiled corpus (the bytes of the DLL + PDB).</summary>
internal sealed record CompiledCorpus(byte[] Assembly, byte[] Pdb, string ProjectDirectory, IReadOnlyDictionary<string, string> Sources);

/// <summary>
/// The scaffold for unit tests of the IL engine: compiles C# with Roslyn in Debug / Release, plans and instruments it, and runs the instrumented assembly
/// together with the fake runtime (<c>Corpus/FakeRuntime.cs</c>) in a collectible AssemblyLoadContext.
/// </summary>
/// <remarks>
/// The references are the reference pack of the SDK (as in the build of a real project, the assembly of type names is System.Runtime). If it is not found, the implementation assemblies of the running runtime.
/// The documents are placed under a placeholder project directory that does not exist, and a fake <see cref="ISourceFileSystem"/> answers whether a file exists.
/// </remarks>
internal static class IlEngineHarness
{
    public static string ProjectDirectory { get; } = Path.Combine(Path.GetTempPath(), "rtd-il-corpus");

    public static IReadOnlyList<string> ReferencePaths { get; } = FindReferencePaths();

    private static readonly Lazy<string> FakeRuntime = new(CompileFakeRuntime);

    public static string FakeRuntimePath => FakeRuntime.Value;

    public static string ReadCorpus(string fileName)
    {
        using var stream = typeof(IlEngineHarness).Assembly.GetManifestResourceStream($"IlEngineCorpus.{fileName}")
            ?? throw new InvalidOperationException($"corpus '{fileName}' is not embedded");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Compiles the corpus. The keys of <paramref name="sources"/> are paths relative to the project directory.</summary>
    /// <param name="projectDirectory">Where the documents of the PDB point. The default is a folder that does not exist (the tests that run in memory); a test that goes through files passes the folder it wrote the sources to.</param>
    public static CompiledCorpus Compile(
        IReadOnlyDictionary<string, string> sources,
        OptimizationLevel optimization,
        OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary,
        string assemblyName = "Corpus",
        string? projectDirectory = null)
    {
        projectDirectory ??= ProjectDirectory;
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var trees = sources
            .Select(source => CSharpSyntaxTree.ParseText(
                SourceText.From(source.Value, Encoding.UTF8, SourceHashAlgorithm.Sha256),
                parseOptions,
                Path.Combine(projectDirectory, source.Key)))
            .ToList();
        // Equivalent to the implicit usings of the SDK. Placed under obj, so it is not instrumented (also serves as a check that generated code is excluded)
        trees.Add(CSharpSyntaxTree.ParseText(
            SourceText.From(GlobalUsings, Encoding.UTF8, SourceHashAlgorithm.Sha256),
            parseOptions,
            Path.Combine(projectDirectory, "obj", "GlobalUsings.g.cs")));

        var compilation = CSharpCompilation.Create(
            assemblyName,
            trees,
            ReferencePaths.Select(path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(outputKind, allowUnsafe: true, optimizationLevel: optimization, nullableContextOptions: NullableContextOptions.Enable));
        using var pe = new MemoryStream();
        using var pdb = new MemoryStream();
        var result = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        if (!result.Success)
        {
            throw new InvalidOperationException("corpus compile failed:\n" + string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        }

        return new CompiledCorpus(pe.ToArray(), pdb.ToArray(), projectDirectory, sources);
    }

    public static InstrumentationPlan Plan(CompiledCorpus corpus, IReferencedTypeInspector? referencedTypes = null)
    {
        using var inspector = new ReferenceAssemblyTypeInspector(ReferencePaths);
        using var assembly = new CompiledAssembly(corpus.Assembly, corpus.Pdb);
        var planner = new InstrumentationPlanner(new CorpusFileSystem(corpus), referencedTypes ?? inspector);
        return planner.Plan(assembly, Policy(corpus));
    }

    public static AssemblyInstrumentationResult Instrument(CompiledCorpus corpus) =>
        Instrument(corpus.Assembly, corpus.Pdb, corpus);

    public static AssemblyInstrumentationResult Instrument(byte[] assembly, byte[] pdb, CompiledCorpus corpus, bool embedSourceSnapshot = true, bool executionNodes = true)
    {
        using var inspector = new ReferenceAssemblyTypeInspector(ReferencePaths);
        var files = new CorpusFileSystem(corpus);
        var orchestrator = new AssemblyInstrumentationOrchestrator(new InstrumentationPlanner(files, inspector), new ProbeWeaver(), files);
        return orchestrator.Instrument(new AssemblyInstrumentationRequest(
            assembly,
            pdb,
            FakeRuntimePath,
            ReferencePaths,
            corpus.ProjectDirectory,
            [Path.Combine(corpus.ProjectDirectory, "obj"), Path.Combine(corpus.ProjectDirectory, "bin")],
            "Corpus",
            "",
            embedSourceSnapshot,
            executionNodes));
    }

    /// <summary>
    /// Compiles a project on disk (*.cs under <paramref name="projectDirectory"/>, except obj / bin) and, like a build, outputs the DLL and portable PDB to obj.
    /// Also writes a reference list of the same form as targets to obj, and returns a request to the file-based entry point (<see cref="AssemblyInstrumentationFacade.InstrumentBuildOutput"/>).
    /// </summary>
    /// <remarks>Sources are read from the bytes of the files (the checksum in the PDB is the SHA256 of the raw bytes on disk; whether there is a BOM is also kept).</remarks>
    public static BuildOutputInstrumentationRequest CompileProjectOnDisk(string projectDirectory, string projectName)
    {
        var obj = Path.Combine(projectDirectory, "obj");
        var bin = Path.Combine(projectDirectory, "bin");
        var trees = Directory.EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.StartsWith(obj + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                           && !path.StartsWith(bin + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .Select(path =>
            {
                using var stream = File.OpenRead(path);
                return CSharpSyntaxTree.ParseText(
                    SourceText.From(stream, checksumAlgorithm: SourceHashAlgorithm.Sha256),
                    new CSharpParseOptions(LanguageVersion.Latest),
                    path);
            })
            .ToList();

        var compilation = CSharpCompilation.Create(
            projectName,
            trees,
            ReferencePaths.Select(path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug));
        Directory.CreateDirectory(obj);
        var assemblyPath = Path.Combine(obj, projectName + ".dll");
        var pdbPath = Path.Combine(obj, projectName + ".pdb");
        EmitResult result;
        using (var pe = File.Create(assemblyPath))
        using (var pdb = File.Create(pdbPath))
        {
            result = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        }

        if (!result.Success)
        {
            throw new InvalidOperationException("project compile failed:\n" + string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        }

        var referenceListPath = Path.Combine(obj, "referencelist.txt");
        File.WriteAllLines(referenceListPath, ReferencePaths);
        return new BuildOutputInstrumentationRequest(
            assemblyPath,
            pdbPath,
            FakeRuntimePath,
            referenceListPath,
            projectDirectory,
            [obj, bin],
            projectName);
    }

    /// <summary>Creates, from the embedded resources of an instrumented DLL (on disk), the same registration message as the debuggee sends (the bytes are as embedded).</summary>
    public static RealtimeDebugger.Protocol.Messages.ProjectRegistrationMessage RegistrationOf(string assemblyPath)
    {
        var map = ReadEmbeddedMap(assemblyPath);
        var archive = ReadEmbeddedResource(assemblyPath, InstrumentationMapFile.EmbeddedSourceSnapshotResourceName);
        return new()
        {
            BuildIdGuid = map.BuildId,
            ProjectName = map.ProjectName,
            InstrumentationMapBytes = ReadEmbeddedResource(assemblyPath, InstrumentationMapFile.EmbeddedMapResourceName)!,
            SourceSnapshotBytes = archive,
            SourceSnapshotStatus = archive is null
                ? RealtimeDebugger.Protocol.Messages.SourceSnapshotStatus.NotEmbedded
                : RealtimeDebugger.Protocol.Messages.SourceSnapshotStatus.Included,
        };
    }

    /// <summary>Decompresses and reads the Map embedded in an instrumented DLL (on disk).</summary>
    public static ProjectInstrumentationMap ReadEmbeddedMap(string assemblyPath)
    {
        using var compressed = new MemoryStream(ReadEmbeddedResource(assemblyPath, InstrumentationMapFile.EmbeddedMapResourceName)
            ?? throw new InvalidOperationException($"No embedded Instrumentation Map: {assemblyPath}"));
        return ProjectInstrumentationMapSerializer.DeserializeCompressed(compressed)!;
    }

    /// <summary>Reads the sources embedded in an instrumented DLL (on disk), as zip entry name → content. null if none are embedded.</summary>
    public static IReadOnlyDictionary<string, byte[]>? ReadEmbeddedSourceSnapshot(string assemblyPath)
    {
        if (ReadEmbeddedResource(assemblyPath, InstrumentationMapFile.EmbeddedSourceSnapshotResourceName) is not { } archive)
        {
            return null;
        }

        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(archive));
        return zip.Entries.ToDictionary(entry => entry.FullName, entry =>
        {
            using var content = new MemoryStream();
            entry.Open().CopyTo(content);
            return content.ToArray();
        });
    }

    /// <summary>The names of the assemblies the DLL references, in the order of its metadata.</summary>
    public static IReadOnlyList<string> ReadAssemblyReferenceNames(string assemblyPath)
    {
        using var pe = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(assemblyPath));
        var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        return [.. metadata.AssemblyReferences.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name))];
    }

    /// <summary>The content of an embedded resource of the DLL (one held by the assembly itself). null if absent.</summary>
    public static byte[]? ReadEmbeddedResource(string assemblyPath, string name)
    {
        using var pe = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(assemblyPath));
        var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        foreach (var handle in metadata.ManifestResources)
        {
            var resource = metadata.GetManifestResource(handle);
            if (!resource.Implementation.IsNil || metadata.GetString(resource.Name) != name)
            {
                continue;
            }

            // Resources are laid out as length (4 bytes) + content, at offsets from the start of the Resources directory of the CLI header
            var directory = pe.PEHeaders.CorHeader!.ResourcesDirectory;
            var reader = pe.GetSectionData(directory.RelativeVirtualAddress + (int)resource.Offset).GetReader();
            return reader.ReadBytes(reader.ReadInt32());
        }

        return null;
    }

    public static SourceDocumentPolicy Policy(CompiledCorpus corpus) =>
        new(corpus.ProjectDirectory, [Path.Combine(corpus.ProjectDirectory, "obj"), Path.Combine(corpus.ProjectDirectory, "bin")]);

    /// <summary>Loads the instrumented assembly together with the fake runtime. When done, unload with <see cref="LoadedCorpus.Dispose"/>.</summary>
    public static LoadedCorpus Load(AssemblyInstrumentationResult result) => new(result.AssemblyImage!, result.PdbImage!);

    private const string GlobalUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    private static IReadOnlyList<string> FindReferencePaths()
    {
        // Find the reference pack of the SDK (dotnet/packs/Microsoft.NETCore.App.Ref/<ver>/ref/net<major>.0) from the running runtime (dotnet/shared/Microsoft.NETCore.App/<ver>)
        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var dotnetRoot = Path.GetFullPath(Path.Combine(runtimeDirectory, "..", "..", ".."));
        var major = Environment.Version.Major;
        var packs = Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Ref");
        if (Directory.Exists(packs))
        {
            var refDirectory = Directory.EnumerateDirectories(packs)
                .Select(version => Path.Combine(version, "ref", $"net{major}.0"))
                .Where(Directory.Exists)
                .OrderByDescending(path => Version.TryParse(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path))), out var v) ? v : new Version())
                .FirstOrDefault();
            if (refDirectory is not null)
            {
                return [.. Directory.EnumerateFiles(refDirectory, "*.dll")];
            }
        }

        return [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)];
    }

    private static string CompileFakeRuntime()
    {
        var tree = CSharpSyntaxTree.ParseText(ReadCorpus("FakeRuntime.cs"), new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create(
            "FakeInstrumentationRuntime",
            [tree],
            ReferencePaths.Select(path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var directory = Path.Combine(Path.GetTempPath(), "rtd-il-fake-runtime", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "FakeInstrumentationRuntime.dll");
        var result = compilation.Emit(path);
        if (!result.Success)
        {
            throw new InvalidOperationException("fake runtime compile failed:\n" + string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        }

        return path;
    }

    /// <summary>All documents of the corpus exist (the directory is a placeholder, so the disk is not checked).</summary>
    private sealed class CorpusFileSystem(CompiledCorpus corpus) : ISourceFileSystem
    {
        public bool Exists(string absolutePath) => true;

        public byte[] ReadAllBytes(string absolutePath) =>
            FileBytes(corpus.Sources[Path.GetRelativePath(corpus.ProjectDirectory, absolutePath)]);
    }

    /// <summary>The raw bytes of a corpus document when made into a file (with a BOM, because <see cref="Compile"/> passes it as a UTF-8 SourceText).</summary>
    public static byte[] FileBytes(string source) => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(source)];
}

/// <summary>A collectible AssemblyLoadContext that has loaded the fake runtime and the instrumented assembly.</summary>
internal sealed class LoadedCorpus : IDisposable
{
    private readonly CorpusLoadContext _context;

    public LoadedCorpus(byte[] assembly, byte[] pdb)
    {
        _context = new CorpusLoadContext();
        Runtime = _context.LoadFromAssemblyPath(IlEngineHarness.FakeRuntimePath);
        _context.Runtime = Runtime;
        Assembly = _context.LoadFromStream(new MemoryStream(assembly), new MemoryStream(pdb));
    }

    public Assembly Assembly { get; }

    public Assembly Runtime { get; }

    private Type Facade => Runtime.GetType("RealtimeDebugger.Instrumentation.Public.InstrumentationFacade")!;

    /// <summary>The calls recorded by the fake runtime ("emit N" / "values N [..]" / "wait N").</summary>
    public IReadOnlyList<string> Log => Snapshot("Log");

    public void ClearLog() => Clear("Log");

    public void ClearNodeLog() => Clear("NodeLog");

    public void ClearChildLog() => Clear("ChildLog");

    // Return the log as a copy. The continuation of an await adds an "exit" on another thread even after the call has returned its result, so
    // handing out the raw list would let it be added to while being read, which breaks the enumeration
    private IReadOnlyList<string> Snapshot(string field)
    {
        var log = (List<string>)Facade.GetField(field)!.GetValue(null)!;
        lock (log)
        {
            return [.. log];
        }
    }

    private void Clear(string field)
    {
        var log = (List<string>)Facade.GetField(field)!.GetValue(null)!;
        lock (log)
        {
            log.Clear();
        }
    }

    public int Registrations => (int)Facade.GetField("Registrations")!.GetValue(null)!;

    public bool CaptureValues
    {
        set => Facade.GetField("CaptureValues")!.SetValue(null, value);
    }

    /// <summary>The entry statements that create a node (the fake runtime's way of saying that this method has a Tracepoint).</summary>
    public HashSet<int> NodeEntries => (HashSet<int>)Facade.GetField("NodeEntries")!.GetValue(null)!;

    /// <summary>The entries and exits of the wrappers recorded by the fake runtime ("enter entry-statement node-number parent-number" / "exit node-number").</summary>
    public IReadOnlyList<string> NodeLog => Snapshot("NodeLog");

    /// <summary>The log of methods called from inside a node that became nodes ("entry-statement in current-loop-of-the-caller").</summary>
    public IReadOnlyList<string> ChildLog => Snapshot("ChildLog");

    /// <summary>The number of the current node of this thread (0 means no node).</summary>
    public long CurrentNode => (long)Facade.GetProperty("CurrentNode")!.GetValue(null)!;

    /// <summary>Calls a method (for a Task, waits until it completes and returns the result; for an IEnumerable, enumerates it to the end).</summary>
    public object? Invoke(string typeName, string methodName, object? instance, params object?[] arguments)
    {
        var type = Assembly.GetType(typeName) ?? throw new InvalidOperationException($"type {typeName} not found");
        var method = type.GetMethod(methodName) ?? throw new InvalidOperationException($"method {methodName} not found");
        var result = method.Invoke(instance, arguments);
        return Complete(result);
    }

    public static object? Complete(object? result)
    {
        switch (result)
        {
            case Task task:
                task.GetAwaiter().GetResult();
                return task.GetType().GetProperty("Result")?.GetValue(task);
            case System.Collections.IEnumerable enumerable when result is not string:
                foreach (var _ in enumerable)
                {
                }

                return result;
            default:
                return result;
        }
    }

    public void Dispose() => _context.Unload();

    private sealed class CorpusLoadContext() : AssemblyLoadContext(isCollectible: true)
    {
        public Assembly? Runtime { get; set; }

        protected override Assembly? Load(AssemblyName assemblyName) =>
            assemblyName.Name == "FakeInstrumentationRuntime" ? Runtime : null;
    }
}
