using Microsoft.CodeAnalysis;
using RealtimeDebugger.Instrumentation.Infrastructure;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Transformation;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Registration;

/// <summary>The reader the debuggee uses for what is embedded in an instrumented DLL: the Map is expanded for use, and the bytes passed to the debugger are taken out as embedded.</summary>
public sealed class InstrumentationMapResourceLoaderTests
{
    private static CompiledCorpus Corpus() =>
        IlEngineHarness.Compile(new Dictionary<string, string> { ["Samples.cs"] = IlEngineHarness.ReadCorpus("Samples.cs") }, OptimizationLevel.Debug);

    [Fact]
    public void ExpandMap_ShouldExpandTheEmbeddedMap()
    {
        var result = IlEngineHarness.Instrument(Corpus());
        using var loaded = IlEngineHarness.Load(result);

        var map = InstrumentationMapResourceLoader.ExpandMap(InstrumentationMapResourceLoader.ReadEmbeddedBuild(loaded.Assembly));

        Assert.Equal(result.Map!.BuildId, map.BuildId);
        Assert.Equal(result.Map.StatementMappings.Count, map.StatementMappings.Count);
    }

    [Fact]
    public void ReadEmbeddedBuild_ShouldReturnTheEmbeddedBytesAsIs()
    {
        var result = IlEngineHarness.Instrument(Corpus());
        using var loaded = IlEngineHarness.Load(result);

        var build = InstrumentationMapResourceLoader.ReadEmbeddedBuild(loaded.Assembly);

        Assert.Equal(ResourceBytes(loaded.Assembly, InstrumentationMapFile.EmbeddedMapResourceName), build.CompressedMap);
        Assert.Equal(result.Map!.BuildId, ProjectInstrumentationMapSerializer.DeserializeCompressed(new MemoryStream(build.CompressedMap))!.BuildId);
        Assert.Equal(ResourceBytes(loaded.Assembly, InstrumentationMapFile.EmbeddedSourceSnapshotResourceName), build.SourceSnapshotArchive);
    }

    [Fact]
    public void ReadEmbeddedBuild_ShouldHaveNoSourceSnapshot_WhenTheBuildTurnedItOff()
    {
        var corpus = Corpus();
        var result = IlEngineHarness.Instrument(corpus.Assembly, corpus.Pdb, corpus, embedSourceSnapshot: false);
        using var loaded = IlEngineHarness.Load(result);

        var build = InstrumentationMapResourceLoader.ReadEmbeddedBuild(loaded.Assembly);

        Assert.NotEmpty(build.CompressedMap);
        Assert.Null(build.SourceSnapshotArchive);
    }

    private static byte[] ResourceBytes(System.Reflection.Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
