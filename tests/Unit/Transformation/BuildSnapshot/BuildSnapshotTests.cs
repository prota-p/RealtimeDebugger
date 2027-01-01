using RealtimeDebugger.Tests.Fixtures.Transformation;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Unit.Transformation.Support;
using RealtimeDebugger.Transformation.Public;

namespace RealtimeDebugger.Tests.Unit.Transformation.BuildSnapshot;

/// <summary>
/// Verifies the entry for files (<see cref="AssemblyInstrumentationFacade.InstrumentBuildOutput"/>): the byte-identical snapshot of the instrumented sources embedded in the DLL,
/// baking ContentSha256 into the Map, the update of BuildId over 2 builds, and the behavior when already instrumented or without a PDB. Neither the Map nor sources are written to the working directory of obj.
/// Without going through targets, it writes sources to disk, outputs DLL + PDB to obj with Roslyn, and then instruments.
/// </summary>
public sealed class BuildSnapshotTests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-build-snapshot-" + Guid.NewGuid().ToString("N"))).FullName;

    private string SourceDir => Path.Combine(_root, "src");

    private string AssemblyPath => Path.Combine(SourceDir, "obj", "SnapshotTestProject.dll");

    [Fact]
    public void Instrument_ShouldEmbedByteIdenticalSnapshots_AndBakeContentHashesIntoMap()
    {
        // A source with a BOM is also prepared, to verify that the copy is identical in raw bytes (the BOM is preserved).
        WriteSource("Program.cs", "class Program { static void Main() { System.Console.WriteLine(1); } }", withBom: true);
        WriteSource(Path.Combine("Sub", "Helper.cs"), "class Helper { public static int Add(int a, int b) { return a + b; } }", withBom: false);

        var result = CompileAndInstrument();

        Assert.Equal(BuildOutputInstrumentationOutcome.Instrumented, result.Outcome);
        Assert.Empty(result.Warnings);
        var map = IlEngineHarness.ReadEmbeddedMap(AssemblyPath);
        Assert.Equal(result.Map!.BuildId, map.BuildId);
        Assert.NotEqual(Guid.Empty, map.BuildId);
        Assert.Equal(2, map.FileMappings.Count);
        var snapshot = IlEngineHarness.ReadEmbeddedSourceSnapshot(AssemblyPath)!;
        Assert.Equal(2, snapshot.Count);

        foreach (var fileMapping in map.FileMappings)
        {
            var originalBytes = File.ReadAllBytes(Path.Combine(SourceDir, fileMapping.FileRelativePath));

            // The snapshot is a byte-identical copy of the original, and the hash in the Map verifies both.
            Assert.Equal(originalBytes, snapshot[SourceSnapshotArchive.EntryName(fileMapping.FileRelativePath)]);
            Assert.Equal(SourceContentHash.Compute(originalBytes), fileMapping.ContentSha256);
        }

        // The debugger receives what is embedded from the debuggee, so neither the Map nor sources are written to the working directory.
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(SourceDir, "obj"), InstrumentationMapFile.Name, SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(SourceDir, "obj"), InstrumentationMapFile.SourceSnapshotDirectoryName, SearchOption.AllDirectories));
    }

    [Fact]
    public void SecondBuild_ShouldGetNewBuildId_AndFollowCurrentSources()
    {
        WriteSource("Program.cs", "class Program { static void Main() { System.Console.WriteLine(1); } }", withBom: false);
        WriteSource("Helper.cs", "class Helper { public static int Add(int a, int b) { return a + b; } }", withBom: false);
        CompileAndInstrument();
        var firstMap = IlEngineHarness.ReadEmbeddedMap(AssemblyPath);

        // Edits a source, removes Program.cs from the project, and does the second build (compile + instrument).
        WriteSource("Helper.cs", "class Helper { public static int Add(int a, int b) { return a + b + 1; } }", withBom: false);
        File.Delete(Path.Combine(SourceDir, "Program.cs"));
        CompileAndInstrument();
        var secondMap = IlEngineHarness.ReadEmbeddedMap(AssemblyPath);

        // The BuildId changes with every build, and the hashes are consistent with the source content of each build.
        Assert.NotEqual(firstMap.BuildId, secondMap.BuildId);
        var helperMapping = Assert.Single(secondMap.FileMappings);
        Assert.Equal(
            SourceContentHash.Compute(File.ReadAllBytes(Path.Combine(SourceDir, "Helper.cs"))),
            helperMapping.ContentSha256);
        Assert.NotEqual(
            firstMap.FileMappings.Single(mapping => mapping.FileRelativePath == "Helper.cs").ContentSha256,
            helperMapping.ContentSha256);

        // The snapshot has only the sources of the build, and a source no longer included is not in it.
        Assert.Equal(["Helper.cs"], IlEngineHarness.ReadEmbeddedSourceSnapshot(AssemblyPath)!.Keys);
    }

    [Fact]
    public void SourceEditedAfterCompilation_ShouldWarn_AndSnapshotTheEditedContent()
    {
        WriteSource("Helper.cs", "class Helper { public static int Add(int a, int b) { return a + b; } }", withBom: false);
        var request = IlEngineHarness.CompileProjectOnDisk(SourceDir, "SnapshotTestProject");

        // The source was edited after compilation and before instrumentation
        WriteSource("Helper.cs", "class Helper { public static int Add(int a, int b) { return a - b; } }", withBom: false);
        var result = AssemblyInstrumentationFacade.InstrumentBuildOutput(request);

        Assert.Equal(BuildOutputInstrumentationOutcome.Instrumented, result.Outcome);
        Assert.Contains("Helper.cs", Assert.Single(result.Warnings));
        var fileMapping = Assert.Single(IlEngineHarness.ReadEmbeddedMap(AssemblyPath).FileMappings);
        Assert.NotEqual(SourceContentHash.Compute(IlEngineHarness.ReadEmbeddedSourceSnapshot(AssemblyPath)!["Helper.cs"]), fileMapping.ContentSha256);
    }

    /// <summary>A build with source embedding turned off embeds only the Map (it does not warn about edits after compilation either; without a copy there is no mismatch).</summary>
    [Fact]
    public void SourceSnapshotTurnedOff_ShouldEmbedOnlyTheMap()
    {
        WriteSource("Helper.cs", "class Helper { public static int Add(int a, int b) { return a + b; } }", withBom: false);
        var request = IlEngineHarness.CompileProjectOnDisk(SourceDir, "SnapshotTestProject") with { EmbedSourceSnapshot = false };

        var result = AssemblyInstrumentationFacade.InstrumentBuildOutput(request);

        Assert.Equal(BuildOutputInstrumentationOutcome.Instrumented, result.Outcome);
        Assert.Equal(result.Map!.BuildId, IlEngineHarness.ReadEmbeddedMap(AssemblyPath).BuildId);
        Assert.Null(IlEngineHarness.ReadEmbeddedSourceSnapshot(AssemblyPath));
    }

    [Fact]
    public void InstrumentedAssembly_ShouldBeLeftAsIs()
    {
        WriteSource("Helper.cs", "class Helper { public static int Add(int a, int b) { return a + b; } }", withBom: false);
        var request = IlEngineHarness.CompileProjectOnDisk(SourceDir, "SnapshotTestProject");
        AssemblyInstrumentationFacade.InstrumentBuildOutput(request);
        var instrumented = File.ReadAllBytes(request.AssemblyPath);

        // A rebuild where compilation was skipped: the DLL is still instrumented (the embedded Map is the mark of being instrumented)
        var again = AssemblyInstrumentationFacade.InstrumentBuildOutput(request);

        Assert.Equal(BuildOutputInstrumentationOutcome.AlreadyInstrumented, again.Outcome);
        Assert.Empty(again.Warnings);
        Assert.Equal(instrumented, File.ReadAllBytes(request.AssemblyPath));
    }

    [Fact]
    public void MissingPdb_ShouldSkipWithWarning_AndLeaveTheAssemblyAsCompiled()
    {
        WriteSource("Helper.cs", "class Helper { public static int Add(int a, int b) { return a + b; } }", withBom: false);
        var request = IlEngineHarness.CompileProjectOnDisk(SourceDir, "SnapshotTestProject");
        var compiled = File.ReadAllBytes(request.AssemblyPath);

        // A build with DebugType embedded / none does not output the PDB of the intermediate output as a separate file
        File.Delete(request.PdbPath);
        var result = AssemblyInstrumentationFacade.InstrumentBuildOutput(request);

        Assert.Equal(BuildOutputInstrumentationOutcome.Skipped, result.Outcome);
        Assert.Single(result.Warnings);
        Assert.Equal(compiled, File.ReadAllBytes(request.AssemblyPath));
    }

    [Fact]
    public void AssemblyWithoutStatements_ShouldBeLeftAsCompiled_WithoutMap()
    {
        // An assembly with only declarations and no statements (in Unity, a package whose sources are all under excluded directories)
        WriteSource("IHelper.cs", "interface IHelper { int Add(int a, int b); }", withBom: false);
        var request = IlEngineHarness.CompileProjectOnDisk(SourceDir, "SnapshotTestProject");
        var compiled = File.ReadAllBytes(request.AssemblyPath);

        var result = AssemblyInstrumentationFacade.InstrumentBuildOutput(request);

        Assert.Equal(BuildOutputInstrumentationOutcome.NoStatements, result.Outcome);
        Assert.Empty(result.Warnings);
        Assert.Equal(compiled, File.ReadAllBytes(request.AssemblyPath));
    }

    [Fact]
    public void StableKeySuffix_ShouldBeAppendedToTheDirectoryKey()
    {
        // Unity: assemblies with the same project directory are told apart by assembly name
        Directory.CreateDirectory(Path.Combine(_root, ".rtd"));
        WriteSource("Helper.cs", "class Helper { public static int Add(int a, int b) { return a + b; } }", withBom: false);
        var request = IlEngineHarness.CompileProjectOnDisk(SourceDir, "Assembly-CSharp") with { StableKeySuffix = "Assembly-CSharp" };

        AssemblyInstrumentationFacade.InstrumentBuildOutput(request);

        Assert.Equal("src/Assembly-CSharp", IlEngineHarness.ReadEmbeddedMap(request.AssemblyPath).ProjectStableKey);
    }

    private BuildOutputInstrumentationResult CompileAndInstrument()
        => AssemblyInstrumentationFacade.InstrumentBuildOutput(IlEngineHarness.CompileProjectOnDisk(SourceDir, "SnapshotTestProject"));

    private void WriteSource(string relativePath, string code, bool withBom)
    {
        var absolutePath = Path.Combine(SourceDir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        File.WriteAllText(absolutePath, code, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: withBom));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // A failure to clean up under temp must not affect the test result.
        }
    }
}
