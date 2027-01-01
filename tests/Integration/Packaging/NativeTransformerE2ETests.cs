using System.Diagnostics;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Transformation;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Integration.Support;

namespace RealtimeDebugger.Tests.Integration.Packaging;

/// <summary>
/// The rewriter compiled ahead of time (code-transformation.md「書き換えツールの 2 つの形」): it writes the same bytes as the one that <c>dotnet</c> runs,
/// the package's build uses it, and a machine where it cannot run falls back to the other one.
/// </summary>
/// <remarks>
/// Ahead-of-time compilation does not stop at code that needs reflection: such code runs and gives another result (the Map was once written as an empty object).
/// So the guard is a comparison of what the two forms write, not that the publish succeeds.
/// </remarks>
[Collection(DotnetBuildingCollection.Name)]
[Trait("Category", "Integration")]
public sealed class NativeTransformerE2ETests : IDisposable
{
    private const string ProjectName = "App";
    private const string FallbackNotice = "the ahead-of-time rewriter could not run here";

    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("rtd-native-transformer-");
    private readonly PackageUserRepository _repository = new("native");

    public void Dispose()
    {
        _repository.Dispose();
        try
        {
            _work.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Antivirus sometimes has a newly created DLL open. It is a temporary folder, so it may be left
        }
    }

    [Fact]
    public async Task NativeAndPortableTransformers_ShouldWriteTheSameBytes()
    {
        Assert.SkipWhen(NativeTransformer.RuntimeIdentifier == null, NativeTransformer.SkipReason);
        var native = await NativeTransformer.PublishedAsync();

        // The corpus holds every shape the rewriter treats differently (async, iterators, constructors, try regions, loops)
        var request = WriteCompiledCorpus();

        // BuildId is the only input that differs between two runs, so it is fixed
        var buildId = Guid.Parse("0f4a354d-d554-4a28-8c70-b7853dbd95d5");
        var (nativeAssembly, nativePdb) = await InstrumentCopyAsync("native", native.Executable, [], request, buildId);
        var (portableAssembly, portablePdb) = await InstrumentCopyAsync("portable", DotnetHost.Path, [PortableTransformer()], request, buildId);

        var map = IlEngineHarness.ReadEmbeddedMap(nativeAssembly);
        Assert.Equal(buildId, map.BuildId);
        Assert.NotEmpty(map.StatementMappings);
        Assert.True(File.ReadAllBytes(portableAssembly).AsSpan().SequenceEqual(File.ReadAllBytes(nativeAssembly)), "the two forms of the rewriter wrote different DLLs");
        Assert.True(File.ReadAllBytes(portablePdb).AsSpan().SequenceEqual(File.ReadAllBytes(nativePdb)), "the two forms of the rewriter wrote different PDBs");
    }

    [Fact]
    public async Task NativeTransformerPublish_ShouldOnlyWarnAboutCodeTheRewriterDoesNotReach()
    {
        Assert.SkipWhen(NativeTransformer.RuntimeIdentifier == null, NativeTransformer.SkipReason);
        Assert.SkipWhen(NativeTransformer.IsPrebuilt, "the rewriter under test was compiled elsewhere; its warnings are not known here");
        var native = await NativeTransformer.PublishedAsync();

        // Mono.Cecil looks up its symbol reader and writer by name when none is given. The rewriter always gives them (ProbeWeaver), so this code does not run.
        // Any other warning is code that may behave differently when compiled ahead of time
        Assert.All(native.LinkerWarnings, warning => Assert.Contains("Mono.Cecil.Cil.SymbolProvider.", warning));
    }

    [Fact]
    public async Task PackageBuild_ShouldUseTheNativeTransformer_AndFallBackWhenItCannotRun()
    {
        Assert.SkipWhen(NativeTransformer.RuntimeIdentifier == null, NativeTransformer.SkipReason);
        WriteProject();

        var output = await _repository.DotnetAsync("build", ProjectName, "-c", "Debug", "-p:RtdbInstrument=true");
        Assert.True(File.Exists(PackageUserRepository.InstrumentationPackageFile("tools", NativeTransformer.RuntimeIdentifier!, Path.GetFileName((await NativeTransformer.PublishedAsync()).Executable))));
        Assert.DoesNotContain(FallbackNotice, output);
        Assert.NotNull(InstrumentedMap());

        // A file that the OS refuses to run stands for a machine whose policy blocks the executable, or whose C library it was not built for
        var blocked = Path.Combine(_work.FullName, OperatingSystem.IsWindows() ? "blocked.exe" : "blocked");
        File.WriteAllText(blocked, "not an executable");
        output = await _repository.DotnetAsync("build", ProjectName, "-c", "Debug", "-p:RtdbInstrument=true", "--no-incremental", $"-p:RtdbNativeTransformer={blocked}");
        Assert.Contains(FallbackNotice, output);
        Assert.NotNull(InstrumentedMap());

        // Turned off, the attempt is not made
        output = await _repository.DotnetAsync(
            "build", ProjectName, "-c", "Debug", "-p:RtdbInstrument=true", "--no-incremental", $"-p:RtdbNativeTransformer={blocked}", "-p:RtdbUseNativeTransformer=false");
        Assert.DoesNotContain(FallbackNotice, output);
        Assert.NotNull(InstrumentedMap());
    }

    /// <summary>Leaves the corpus on disk as a build would: the source, and the DLL, PDB and reference list under obj.</summary>
    private Transformation.Public.BuildOutputInstrumentationRequest WriteCompiledCorpus()
    {
        const string FileName = "Samples.cs";
        var project = Directory.CreateDirectory(Path.Combine(_work.FullName, "corpus")).FullName;
        var obj = Directory.CreateDirectory(Path.Combine(project, "obj")).FullName;
        var source = IlEngineHarness.ReadCorpus(FileName);
        File.WriteAllBytes(Path.Combine(project, FileName), IlEngineHarness.FileBytes(source));
        var corpus = IlEngineHarness.Compile(
            new Dictionary<string, string> { [FileName] = source }, Microsoft.CodeAnalysis.OptimizationLevel.Debug, projectDirectory: project);

        var assembly = Path.Combine(obj, "Corpus.dll");
        var pdb = Path.Combine(obj, "Corpus.pdb");
        var references = Path.Combine(obj, "referencelist.txt");
        File.WriteAllBytes(assembly, corpus.Assembly);
        File.WriteAllBytes(pdb, corpus.Pdb);
        File.WriteAllLines(references, IlEngineHarness.ReferencePaths);
        return new(assembly, pdb, IlEngineHarness.FakeRuntimePath, references, project, [obj, Path.Combine(project, "bin")], "Corpus");
    }

    private byte[]? InstrumentedMap() =>
        IlEngineHarness.ReadEmbeddedResource(
            Path.Combine(_repository.PathOf(ProjectName), "bin", "Rtd", "Debug", "net10.0", ProjectName + ".dll"), InstrumentationMapFile.EmbeddedMapResourceName);

    private static string PortableTransformer()
    {
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        return Path.Combine(PackageUserRepository.RepositoryRoot(), "src", "Transformation", "bin", configuration, "net10.0", "RealtimeDebugger.Transformation.dll");
    }

    /// <summary>Copies the compiled DLL and PDB into a folder of their own and rewrites them there with the given rewriter (the same arguments as the MSBuild targets pass).</summary>
    private async Task<(string Assembly, string Pdb)> InstrumentCopyAsync(
        string name, string executable, string[] leadingArguments, Transformation.Public.BuildOutputInstrumentationRequest request, Guid buildId)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_work.FullName, name)).FullName;
        var assembly = Path.Combine(directory, Path.GetFileName(request.AssemblyPath));
        var pdb = Path.Combine(directory, Path.GetFileName(request.PdbPath));
        File.Copy(request.AssemblyPath, assembly);
        File.Copy(request.PdbPath, pdb);

        var startInfo = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        string[] arguments =
        [
            .. leadingArguments,
            "--assembly", assembly, "--pdb", pdb, "--runtime", request.RuntimeAssemblyPath, "--references", request.ReferenceListPath,
            "--project", request.ProjectDirectory, "--exclude", request.ExcludedDirectories[0], "--exclude", request.ExcludedDirectories[1],
            "--projectname", request.ProjectName, "--build-id", buildId.ToString("D"),
        ];
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode == 0, $"the {name} rewriter failed with exit code {process.ExitCode}:\n{output}{await error}");
        return (assembly, pdb);
    }

    private void WriteProject()
    {
        _repository.Write(Path.Combine(ProjectName, ProjectName + ".csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                {PackageUserRepository.PackageReference}
              </ItemGroup>
            </Project>
            """);
        _repository.Write(Path.Combine(ProjectName, "Program.cs"), """
            Console.WriteLine("started");
            """);
    }
}
