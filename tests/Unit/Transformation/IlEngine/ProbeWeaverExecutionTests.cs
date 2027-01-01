using RealtimeDebugger.Tests.Fixtures.Transformation;
using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Unit.Transformation.Support;
using RealtimeDebugger.Transformation.Public;

namespace RealtimeDebugger.Tests.Unit.Transformation.IlEngine;

/// <summary>
/// Verifies the inserted probes by running the instrumented corpus together with a fake runtime:
/// the sequence of recorded StatementIds and the values, that every syntax runs without breaking, the PDB (the sequence point of a statement is the start of the probe), the embedded Map, and skipping a second instrumentation.
/// </summary>
public sealed class ProbeWeaverExecutionTests
{
    private static CompiledCorpus Corpus(OptimizationLevel optimization) =>
        IlEngineHarness.Compile(new Dictionary<string, string> { ["Samples.cs"] = IlEngineHarness.ReadCorpus("Samples.cs") }, optimization);

    [Fact]
    [Trait("Spec", "Spec.WaitPoint.CaptureBeforeWait")]
    public void Instrument_ShouldRecordEachStatementInOrder_WithEmitThenValuesThenWait()
    {
        var corpus = Corpus(OptimizationLevel.Debug);
        var result = IlEngineHarness.Instrument(corpus);
        using var loaded = IlEngineHarness.Load(result);
        var samples = Activator.CreateInstance(loaded.Assembly.GetType("Corpus.Samples")!);
        // The records of initializers that ran during construction are not checked
        loaded.ClearLog();

        loaded.Invoke("Corpus.Samples", "Plain_Locals", samples, 1, "ab");

        var map = result.Map!;
        var method = map.FileMappings.Single().MethodMappings.FindIndex(m => m.MethodName == "Corpus.Samples.Plain_Locals(int, string)");
        var ids = map.StatementMappings.Select((statement, id) => (statement, id)).Where(pair => pair.statement.MethodId == method).Select(pair => pair.id).ToList();
        var expected = ids.SelectMany(id => new[] { $"emit {id}", ValuesLine(id, loaded.Log), $"wait {id}" }).ToList();
        Assert.Equal(expected, loaded.Log);

        // Just before `var y = x * 2;`: this, the parameters, and the assigned x (y not yet)
        var atY = ids.Single(id => map.StatementMappings[id].Span.StartLine == 19);
        Assert.Equal(["this", "a", "b", "x"], map.StatementMappings[atY].Locals.Select(variable => variable.Name));
        Assert.Contains($"values {atY} [Corpus.Samples, 1, ab, 3]", loaded.Log);
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Instrument_ShouldRecordSharedInitializerOnce_FromEitherConstructor(OptimizationLevel optimization)
    {
        var result = IlEngineHarness.Instrument(Corpus(optimization));
        using var loaded = IlEngineHarness.Load(result);
        var type = loaded.Assembly.GetType("Corpus.SharedInitializers")!;
        var map = result.Map!;
        var initializer = map.StatementMappings.FindIndex(statement => statement.Span.StartLine == 482);
        var baseCallOfSecond = map.StatementMappings.FindIndex(statement => statement.Span.StartLine == 492);

        Activator.CreateInstance(type);
        Activator.CreateInstance(type, 3);

        // Whichever ctor constructs it, the same statement runs once each. There are no values (the ctor parameters are not in the common part, and this is still under construction, so it is not shown)
        Assert.Equal(2, loaded.Log.Count(line => line == $"emit {initializer}"));
        Assert.Equal(2, loaded.Log.Count(line => line == $"values {initializer} []"));
        Assert.Equal(1, loaded.Log.Count(line => line == $"emit {baseCallOfSecond}"));
        Assert.Equal(-1, map.StatementMappings[initializer].MethodId);
    }

    [Fact]
    public void Instrument_ShouldRecordInitializerOnce_WhenConstructorChainsWithThis()
    {
        var result = IlEngineHarness.Instrument(Corpus(OptimizationLevel.Debug));
        using var loaded = IlEngineHarness.Load(result);
        var initializer = result.Map!.StatementMappings.FindIndex(statement => statement.Span.StartLine == 459);

        Activator.CreateInstance(loaded.Assembly.GetType("Corpus.Initializers")!, 3);

        Assert.Equal(1, loaded.Log.Count(line => line == $"emit {initializer}"));
    }

    [Fact]
    public void Instrument_ShouldNotCaptureValues_WhenRuntimeSaysNotTo()
    {
        var result = IlEngineHarness.Instrument(Corpus(OptimizationLevel.Debug));
        using var loaded = IlEngineHarness.Load(result);
        loaded.CaptureValues = false;

        loaded.Invoke("Corpus.Samples", "Plain_Static", null, 2);

        Assert.NotEmpty(loaded.Log);
        Assert.DoesNotContain(loaded.Log, line => line.StartsWith("values", StringComparison.Ordinal));
        Assert.Equal(loaded.Log.Count(line => line.StartsWith("emit", StringComparison.Ordinal)), loaded.Log.Count(line => line.StartsWith("wait", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug, false)]
    [InlineData(OptimizationLevel.Release, false)]
    [InlineData(OptimizationLevel.Debug, true)]
    [InlineData(OptimizationLevel.Release, true)]
    public void Instrument_ShouldKeepEveryCorpusShapeRunnable(OptimizationLevel optimization, bool everyMethodIsExecutionNode)
    {
        var result = IlEngineHarness.Instrument(Corpus(optimization));
        using var loaded = IlEngineHarness.Load(result);
        if (everyMethodIsExecutionNode)
        {
            // Every syntax runs with the same results also on the path where the wrapper makes nodes
            loaded.NodeEntries.UnionWith(result.Map!.StatementMappings.Select(statement => statement.ExecutionNodeEntryStatementId).Where(entry => entry >= 0));
        }

        var assembly = loaded.Assembly;
        var samples = Activator.CreateInstance(assembly.GetType("Corpus.Samples")!);
        var lambdas = Activator.CreateInstance(assembly.GetType("Corpus.Lambdas")!);
        object? Call(string type, string method, object? instance, params object?[] arguments) => loaded.Invoke(type, method, instance, arguments);

        Call("Corpus.Samples", "Plain_Locals", samples, 1, "ab");
        Call("Corpus.Samples", "Plain_Static", null, 2);
        Call("Corpus.Samples", "Plain_NestedBlocks", samples, 1);
        Call("Corpus.Samples", "Plain_OutAndRef", samples, null, 1, 2);
        Call("Corpus.Samples", "Plain_OutVarAndDeconstruct", samples, "42");
        Call("Corpus.Samples", "Plain_PatternVariable", samples, "text");
        Assert.Equal(8, Call("Corpus.Samples", "Async_Basic", samples, 3));
        Call("Corpus.Samples", "Async_LoopWithAwait", samples, new List<int> { 1, 2 });
        Assert.Equal("p!", Call("Corpus.Samples", "Async_Static", null, "p"));
        Call("Corpus.Samples", "Async_TryCatch", samples, 1);
        Call("Corpus.Samples", "Iterator_Basic", samples, 3);
        DrainAsync((IAsyncEnumerable<int>)Call("Corpus.Samples", "Iterator_Async", samples, 2, CancellationToken.None)!);
        Assert.Equal(44, ((Func<int>)Call("Corpus.Samples", "Closure_Capture", samples, 4)!)());
        ((Func<int>)Call("Corpus.Samples", "Closure_CapturesThis", samples, 1)!)();
        Assert.Equal(5, ((Func<int, int>)Call("Corpus.Samples", "Closure_StaticNoCapture", null)!)(2));
        Assert.Equal(20, Call("Corpus.Samples", "Closure_LambdaBodyStatements", samples, 5));
        Assert.Equal(22, Call("Corpus.Samples", "Closure_AsyncPlusLambda", samples, 6));
        Assert.Equal(5, Call("Corpus.Samples", "Closure_NestedLambda", samples, 1));
        Assert.Equal(13, Call("Corpus.Samples", "LocalFn_Capturing", samples, 6));
        Assert.Equal(36, Call("Corpus.Samples", "LocalFn_Static", samples, 3));
        Assert.Equal(3, Call("Corpus.Samples", "Lowering_Foreach", samples, new[] { 1, 2 }));
        Call("Corpus.Samples", "Lowering_UsingStatement", samples);
        Call("Corpus.Samples", "Lowering_UsingDeclaration", samples);
        Call("Corpus.Samples", "Lowering_Lock", samples);
        Assert.Equal(5, Call("Corpus.Samples", "Control_BracelessIfElse", samples, -5));
        Assert.Equal("zero", Call("Corpus.Samples", "Control_SwitchStatement", samples, 0));
        Assert.Equal("one", Call("Corpus.Samples", "Control_SwitchExpression", samples, 1));
        Assert.Equal(3, Call("Corpus.Samples", "Control_InfiniteFor", samples, 3));
        Call("Corpus.Samples", "Control_WhileDo", samples, 2);
        Call("Corpus.Samples", "Expr_Method", samples, 2);
        Call("Corpus.Samples", "get_Expr_Property", samples);
        Call("Corpus.Samples", "get_Item", samples, 0);
        assembly.GetType("Corpus.Samples")!.GetMethod("Generic_Method")!.MakeGenericMethod(typeof(string)).Invoke(samples, ["x", 1]);
        Assert.Equal(3, Call("Corpus.Samples", "Excluded_RefStructAndPointer", samples, new[] { 1, 2 }));

        var boxedStruct = Activator.CreateInstance(assembly.GetType("Corpus.SampleStruct")!);
        Call("Corpus.SampleStruct", "Struct_Instance", boxedStruct, 1);

        var primary = Activator.CreateInstance(assembly.GetType("Corpus.PrimaryCtor")!, 1, "name", 2);
        Assert.Equal(12, Call("Corpus.PrimaryCtor", "Use", primary, 3));
        Assert.Equal(4, Call("Corpus.PrimaryCtor", "UseAsync", primary, 3));

        Assert.Equal(4, LoadedCorpus.Complete(((Func<Task<int>>)Call("Corpus.Lambdas", "AsyncLambda_Capturing", lambdas, 1)!)()));
        LoadedCorpus.Complete(((Func<Task>)Call("Corpus.Lambdas", "AsyncLambda_ThisOnly", lambdas)!)());
        Assert.Equal(5, ((Func<int>)assembly.GetType("Corpus.Lambdas")!.GetMethod("Generic_Closure")!.MakeGenericMethod(typeof(int)).Invoke(lambdas, [5])!)());
        Assert.Equal("v", LoadedCorpus.Complete(assembly.GetType("Corpus.Lambdas")!.GetMethod("Generic_Async")!.MakeGenericMethod(typeof(string)).Invoke(lambdas, ["v"])));

        var person = Activator.CreateInstance(assembly.GetType("Corpus.Person")!, "a", 1);
        Assert.Equal("a:1", Call("Corpus.Person", "Describe", person));
        var initializers = Activator.CreateInstance(assembly.GetType("Corpus.Initializers")!, 3);
        Assert.Equal(46, Call("Corpus.Initializers", "get_Counter", initializers));
        Assert.Equal(7, Call("Corpus.SharedInitializers", "get_Count", Activator.CreateInstance(assembly.GetType("Corpus.SharedInitializers")!)));
        Assert.Equal(12, Call("Corpus.SharedInitializers", "get_Count", Activator.CreateInstance(assembly.GetType("Corpus.SharedInitializers")!, 3)));
        Assert.Equal(3, Call("Corpus.ImplicitCtor", "get_Value", Activator.CreateInstance(assembly.GetType("Corpus.ImplicitCtor")!)));
        Assert.Equal(1, Call("Corpus.DeclaredCtor", "get_Count", Activator.CreateInstance(assembly.GetType("Corpus.DeclaredCtor")!, 7)));
        Assert.Equal(2, Call("Corpus.StructInitializers", "get_Value", Activator.CreateInstance(assembly.GetType("Corpus.StructInitializers")!)));
        Assert.Equal(7, Call("Corpus.StructInitializers", "get_Value", Activator.CreateInstance(assembly.GetType("Corpus.StructInitializers")!, 5)));
        Assert.Equal(7, Call("Corpus.SingleCtorStruct", "get_Value", Activator.CreateInstance(assembly.GetType("Corpus.SingleCtorStruct")!, 5)));
        Assert.Equal(2, Call("Corpus.StaticCtor", "get_Count", null));

        // All planned statements are consistent with the number of recorded values (loading the values raised no exception)
        var map = result.Map!;
        foreach (var line in loaded.Log.Where(line => line.StartsWith("values", StringComparison.Ordinal)))
        {
            var id = int.Parse(line.Split(' ')[1]);
            var values = line[(line.IndexOf('[') + 1)..^1];
            var count = values.Length == 0 ? 0 : values.Split(", ").Length;
            Assert.True(count >= map.StatementMappings[id].Locals.Count, $"statement {id}: {line}");
        }

        Assert.Equal(1, loaded.Registrations);

        // Every node entered has exited (including exceptions, early returns, loops, and resumes of state machines)
        Assert.Equal(everyMethodIsExecutionNode, loaded.NodeLog.Count > 0);
        Assert.Equal(
            loaded.NodeLog.Count(line => line.StartsWith("enter", StringComparison.Ordinal) || line.StartsWith("resume", StringComparison.Ordinal)),
            loaded.NodeLog.Count(line => line.StartsWith("exit", StringComparison.Ordinal)));
        Assert.Equal(0, loaded.CurrentNode);
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Instrument_ShouldMoveEachStatementSequencePointToProbeStart(OptimizationLevel optimization)
    {
        var result = IlEngineHarness.Instrument(Corpus(optimization));

        using var pe = new PEReader(ImmutableArray.Create(result.AssemblyImage!));
        using var pdbProvider = MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(result.PdbImage!));
        var metadata = pe.GetMetadataReader();
        var pdb = pdbProvider.GetMetadataReader();
        // The comparison is by the start of the span (spans in the Map are trimmed just before inner statements, but the sequence points in the PDB keep the original spans)
        var probeStarts = new Dictionary<(int, int), List<int?>>();
        foreach (var method in metadata.MethodDefinitions)
        {
            var debug = pdb.GetMethodDebugInformation(method);
            if (debug.SequencePointsBlob.IsNil)
            {
                continue;
            }

            var points = debug.GetSequencePoints().Where(point => !point.IsHidden).ToList();
            Assert.Equal(points.Select(point => point.Offset).Order(), points.Select(point => point.Offset));
            var il = pe.GetMethodBody(metadata.GetMethodDefinition(method).RelativeVirtualAddress).GetILBytes()!;
            foreach (var point in points)
            {
                var key = (point.StartLine, point.StartColumn);
                if (!probeStarts.TryGetValue(key, out var list))
                {
                    probeStarts[key] = list = [];
                }

                list.Add(LoadedInt32(il, SkipLoopAdvance(il, point.Offset)));
            }
        }

        foreach (var (statement, id) in result.Map!.StatementMappings.Select((statement, id) => (statement, id)))
        {
            Assert.Contains(id, probeStarts[(statement.Span.StartLine, statement.Span.StartColumn)]);
        }
    }

    [Fact]
    public void Instrument_ShouldEmbedInstrumentationMap_AndSkipSecondTime()
    {
        var corpus = Corpus(OptimizationLevel.Debug);
        var first = IlEngineHarness.Instrument(corpus);

        using (var loaded = IlEngineHarness.Load(first))
        {
            using var stream = loaded.Assembly.GetManifestResourceStream(InstrumentationMapFile.EmbeddedMapResourceName)!;
            var embedded = ProjectInstrumentationMapSerializer.DeserializeCompressed(stream)!;
            Assert.Equal(first.Map!.BuildId, embedded.BuildId);
            Assert.Equal(first.Map.StatementMappings.Count, embedded.StatementMappings.Count);
        }

        var second = IlEngineHarness.Instrument(first.AssemblyImage!, first.PdbImage!, corpus);

        Assert.Equal(AssemblyInstrumentationOutcome.Instrumented, first.Outcome);
        Assert.Equal(AssemblyInstrumentationOutcome.AlreadyInstrumented, second.Outcome);
        Assert.Null(second.AssemblyImage);
    }

    [Fact]
    public void Instrument_ShouldEmbedSourceSnapshot_AsZipOfMapFilesWithReadBytes()
    {
        var corpus = Corpus(OptimizationLevel.Debug);

        var result = IlEngineHarness.Instrument(corpus);

        using var loaded = IlEngineHarness.Load(result);
        using var stream = loaded.Assembly.GetManifestResourceStream(InstrumentationMapFile.EmbeddedSourceSnapshotResourceName)!;
        using var archive = new System.IO.Compression.ZipArchive(stream);
        var entry = Assert.Single(archive.Entries);
        Assert.Equal(SourceSnapshotArchive.EntryName(result.Map!.FileMappings.Single().FileRelativePath), entry.FullName);
        using var content = new MemoryStream();
        entry.Open().CopyTo(content);
        Assert.Equal(IlEngineHarness.FileBytes(corpus.Sources["Samples.cs"]), content.ToArray());
        Assert.Empty(result.ChangedSourceFiles!);
    }

    [Fact]
    public void Instrument_ShouldEmbedOnlyTheMap_WhenSourceSnapshotIsTurnedOff()
    {
        var corpus = Corpus(OptimizationLevel.Debug);

        var result = IlEngineHarness.Instrument(corpus.Assembly, corpus.Pdb, corpus, embedSourceSnapshot: false);

        using var loaded = IlEngineHarness.Load(result);
        Assert.Equal(
            [InstrumentationMapFile.EmbeddedMapResourceName],
            loaded.Assembly.GetManifestResourceNames());
    }

    [Fact]
    public void Instrument_ShouldRecordContentHashFromPdbChecksum()
    {
        var corpus = Corpus(OptimizationLevel.Debug);

        var result = IlEngineHarness.Instrument(corpus);

        // The raw bytes of the "file" the compiler saw (when a SourceText is made with UTF-8, the checksum is taken with the BOM)
        var expected = SourceContentHash.Compute(IlEngineHarness.FileBytes(corpus.Sources["Samples.cs"]));
        Assert.Equal(expected, result.Map!.FileMappings.Single().ContentSha256);
        Assert.Equal("Samples.cs", result.Map.FileMappings.Single().FileRelativePath);
    }

    /// <summary>For statements of a method with loops, "if it has its own node, advance the iteration and remember the current loop" goes before the probe (ldloc; brfalse probe; …). Its branch target is the start of the probe.</summary>
    private static int SkipLoopAdvance(byte[] il, int offset)
    {
        var afterLoad = il[offset] switch
        {
            >= 0x06 and <= 0x09 => offset + 1,
            0x11 => offset + 2,
            0xFE when il[offset + 1] == 0x0C => offset + 4,
            // A state machine reads its own node from a field (ldarg.0; ldfld)
            0x02 when il[offset + 1] == 0x7B => offset + 6,
            _ => -1,
        };
        if (afterLoad < 0)
        {
            return offset;
        }

        return il[afterLoad] switch
        {
            0x2C => afterLoad + 2 + (sbyte)il[afterLoad + 1],
            0x39 => afterLoad + 5 + BitConverter.ToInt32(il, afterLoad + 1),
            _ => offset,
        };
    }

    /// <summary>The value if the instruction at that place is of the ldc.i4 family (the start of a probe pushes the StatementId).</summary>
    private static int? LoadedInt32(byte[] il, int offset) => il[offset] switch
    {
        0x20 => BitConverter.ToInt32(il, offset + 1),
        0x1F => (sbyte)il[offset + 1],
        >= 0x16 and <= 0x1E => il[offset] - 0x16,
        0x15 => -1,
        _ => null,
    };

    private static string ValuesLine(int id, IReadOnlyList<string> log) =>
        log.Single(line => line.StartsWith($"values {id} [", StringComparison.Ordinal));

    private static void DrainAsync(IAsyncEnumerable<int> sequence)
    {
        var enumerator = sequence.GetAsyncEnumerator();
        while (enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult())
        {
        }

        enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
