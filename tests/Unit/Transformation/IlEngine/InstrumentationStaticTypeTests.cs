using RealtimeDebugger.Tests.Fixtures.Transformation;
using System.Reflection;
using Microsoft.CodeAnalysis;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Transformation.Domain.Models.Planning;

namespace RealtimeDebugger.Tests.Unit.Transformation.IlEngine;

/// <summary>
/// Static types of variables: the type names and numbers the plan records (StaticTypes / StaticTypeId of the Map), and
/// that <c>ResolveStaticType</c>, added to the instrumented assembly, returns the type for a number.
/// </summary>
public sealed class InstrumentationStaticTypeTests
{
    private const string TypeCorpus = """
        namespace Corpus;

        public class Outer
        {
            public class Inner { }
        }

        public class Container<T>
        {
            public class Item { }
        }

        public class Sample
        {
            private sealed class Hidden { }

            public void TypedLocals(int count, string message, Outer outer)
            {
                var inferred = count + 1;
                System.Collections.Generic.List<int> list = new();
                var dictionary = new System.Collections.Generic.Dictionary<string, int>();
                Outer.Inner inner = new();
                Container<int>.Item item = new();
                int[] array = new int[1];
                int[,] grid = new int[1, 1];
                int[][] jagged = new int[1][];
                int? maybe = null;
                (int, string) pair = (1, "a");
                Hidden hidden = new();
                var anonymous = new { X = 1 };
                System.Console.WriteLine(anonymous);
            }

            public void GenericLocals<T>(T value)
            {
                var inferredFromParameter = value;
                var listOfT = new System.Collections.Generic.List<T>();
                System.Console.WriteLine(listOfT);
            }
        }
        """;

    [Fact]
    public void Plan_ShouldRecordStaticTypeNames_AsAssemblyQualifiedClrNames()
    {
        // The references are the SDK's reference packs (the same as a real build), so BCL types appear with the names of the reference assemblies (System.Runtime, System.Collections)
        var variables = VariablesWithTypesOfWidestStatement(TypeCorpus, scopeMarkerVariable: "anonymous");

        Assert.Equal("Corpus.Sample, Corpus", variables["this"]);
        Assert.Equal("System.Int32, System.Runtime", variables["count"]);
        Assert.Equal("System.String, System.Runtime", variables["message"]);
        Assert.Equal("Corpus.Outer, Corpus", variables["outer"]);
        Assert.Equal("System.Int32, System.Runtime", variables["inferred"]);
        Assert.Equal("System.Collections.Generic.List`1[[System.Int32, System.Runtime]], System.Collections", variables["list"]);
        Assert.Equal("System.Collections.Generic.Dictionary`2[[System.String, System.Runtime],[System.Int32, System.Runtime]], System.Collections", variables["dictionary"]);
        Assert.Equal("Corpus.Outer+Inner, Corpus", variables["inner"]);
        Assert.Equal("Corpus.Container`1+Item[[System.Int32, System.Runtime]], Corpus", variables["item"]);
        Assert.Equal("System.Int32[], System.Runtime", variables["array"]);
        Assert.Equal("System.Int32[,], System.Runtime", variables["grid"]);
        Assert.Equal("System.Int32[][], System.Runtime", variables["jagged"]);
        Assert.Equal("System.Nullable`1[[System.Int32, System.Runtime]], System.Runtime", variables["maybe"]);
        Assert.Equal("System.ValueTuple`2[[System.Int32, System.Runtime],[System.String, System.Runtime]], System.Runtime", variables["pair"]);
        Assert.Equal("Corpus.Sample+Hidden, Corpus", variables["hidden"]);
        // An anonymous type keeps its compiler-generated name (the name is for people to read, and the run-time type is returned by the instrumented code)
        Assert.Equal("<>f__AnonymousType0`1[[System.Int32, System.Runtime]], Corpus", variables["anonymous"]);
    }

    [Fact]
    public void Plan_ShouldNumberEachStaticTypeOnce_InOrderOfFirstAppearance()
    {
        var (plan, _) = Plan(TypeCorpus);
        var variables = plan.Statements.SelectMany(statement => statement.Locals).ToList();

        // The same type has one number. The number is the position in the table, and the type name can be looked up by it
        Assert.Equal(plan.StaticTypes.Names.Distinct().Count(), plan.StaticTypes.Names.Count);
        Assert.Equal(variables.Select(variable => variable.StaticTypeName).OfType<string>().Distinct(), plan.StaticTypes.Names);
        Assert.All(variables, variable =>
            Assert.Equal(variable.StaticTypeName, plan.StaticTypes.IdOf(variable) is { } id ? plan.StaticTypes.Names[id] : null));
    }

    [Fact]
    public void Plan_ShouldRecordNullStaticTypeNames_ForTypeParameterDependentTypes()
    {
        var variables = VariablesWithTypesOfWidestStatement(TypeCorpus, scopeMarkerVariable: "listOfT");

        Assert.Equal("Corpus.Sample, Corpus", variables["this"]);
        Assert.Null(variables["value"]);
        Assert.Null(variables["inferredFromParameter"]);
        Assert.Null(variables["listOfT"]);
    }

    [Fact]
    public void RecordedBclTypeNames_ShouldBeResolvableByTypeGetType()
    {
        // Type names are for people and AI to read, but this confirms that they are correct as the syntax of reflection type names.
        // The corpus (the "Corpus" assembly) is not loaded at run time, so only names that come from the BCL are covered
        var (plan, _) = Plan(TypeCorpus);
        var bclTypeNames = plan.StaticTypes.Names
            .Where(typeName => !typeName.Contains(", Corpus", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(bclTypeNames);
        foreach (var typeName in bclTypeNames)
        {
            Assert.True(Type.GetType(typeName) != null, $"Type.GetType failed: {typeName}");
        }
    }

    [Fact]
    public void InstrumentationMap_ShouldPreserveVariables_ThroughJsonRoundTrip()
    {
        // Verifies the same path as in actual use, where both the debuggee and the debugger read with System.Text.Json and default options
        var map = IlEngineHarness.Instrument(Compile()).Map!;

        var json = System.Text.Json.JsonSerializer.Serialize(map, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        var restored = System.Text.Json.JsonSerializer.Deserialize<ProjectInstrumentationMap>(json);

        Assert.NotNull(restored);
        Assert.Equal(map.StaticTypes, restored!.StaticTypes);
        Assert.Equal(map.StatementMappings.Count, restored.StatementMappings.Count);
        for (var i = 0; i < map.StatementMappings.Count; i++)
        {
            Assert.Equal(
                map.StatementMappings[i].Locals.Select(v => (v.Name, v.StaticTypeId)),
                restored.StatementMappings[i].Locals.Select(v => (v.Name, v.StaticTypeId)));
        }
    }

    [Fact]
    public void ResolveStaticType_ShouldReturnTheTypeUsedByTheInstrumentedCode()
    {
        var result = IlEngineHarness.Instrument(Compile());
        using var loaded = IlEngineHarness.Load(result);
        var map = result.Map!;
        var variables = map.StatementMappings.Last(statement => statement.Locals.Any(variable => variable.Name == "anonymous"))
            .Locals.ToDictionary(variable => variable.Name);
        Type? StaticTypeOf(string name) => ResolveStaticType(loaded, variables[name].StaticTypeId!.Value);

        Assert.Equal(typeof(int), StaticTypeOf("count"));
        Assert.Equal(typeof(List<int>), StaticTypeOf("list"));
        Assert.Equal(typeof(int?), StaticTypeOf("maybe"));
        Assert.Equal(loaded.Assembly.GetType("Corpus.Outer+Inner"), StaticTypeOf("inner"));
        // A type not visible from the type of the added method (a private nested type) is also returned without hitting access checks
        Assert.Equal(loaded.Assembly.GetType("Corpus.Sample+Hidden"), StaticTypeOf("hidden"));
        // An anonymous type (a type that cannot be searched for by name) is also returned by the code itself
        var anonymous = StaticTypeOf("anonymous")!;
        Assert.StartsWith("<>f__AnonymousType0", anonymous.Name, StringComparison.Ordinal);
        Assert.Equal([typeof(int)], anonymous.GenericTypeArguments);
        // Outside the range of the table is null
        Assert.Null(ResolveStaticType(loaded, map.StaticTypes.Count));
    }

    [Fact]
    public void ResolveStaticType_ShouldLoadEachTypeInItsOwnNonInlinedMethod()
    {
        // With the ldtokens lined up in one method, the JIT resolves all the types first, and one assembly that cannot be loaded makes every number fail (measured)
        var result = IlEngineHarness.Instrument(Compile());
        using var loaded = IlEngineHarness.Load(result);
        var instanceType = GeneratedInstance(loaded).GetType();

        var loaders = Enumerable.Range(0, result.Map!.StaticTypes.Count)
            .Select(id => instanceType.GetMethod($"StaticType{id}", BindingFlags.NonPublic | BindingFlags.Static))
            .ToList();

        Assert.All(loaders, loader => Assert.True(
            loader is not null && loader.GetMethodImplementationFlags().HasFlag(MethodImplAttributes.NoInlining),
            "each static type has its own NoInlining loader"));
    }

    private static CompiledCorpus Compile() =>
        IlEngineHarness.Compile(new Dictionary<string, string> { ["C.cs"] = TypeCorpus }, OptimizationLevel.Debug);

    private static object GeneratedInstance(LoadedCorpus loaded) =>
        loaded.Assembly.GetType("GeneratedProjectRuntimeInstance")!.GetField("Instance")!.GetValue(null)!;

    private static Type? ResolveStaticType(LoadedCorpus loaded, int staticTypeId)
    {
        var instance = GeneratedInstance(loaded);
        var method = instance.GetType().GetMethod("ResolveStaticType", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (Type?)method.Invoke(instance, [staticTypeId]);
    }

    /// <summary>Returns the variables of the last statement that contains the given variable (the point with the widest scope in that method) as name → StaticTypeName.</summary>
    private static Dictionary<string, string?> VariablesWithTypesOfWidestStatement(string source, string scopeMarkerVariable)
    {
        var (plan, _) = Plan(source);
        var widest = plan.Statements.Last(statement => statement.Locals.Any(variable => variable.Name == scopeMarkerVariable));
        return widest.Locals.ToDictionary(variable => variable.Name, variable => variable.StaticTypeName);
    }

    private static (InstrumentationPlan Plan, CompiledCorpus Corpus) Plan(string source)
    {
        var corpus = IlEngineHarness.Compile(new Dictionary<string, string> { ["C.cs"] = source }, OptimizationLevel.Debug);
        return (IlEngineHarness.Plan(corpus), corpus);
    }
}
