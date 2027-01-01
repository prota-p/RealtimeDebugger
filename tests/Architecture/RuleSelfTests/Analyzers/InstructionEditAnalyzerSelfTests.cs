using Microsoft.CodeAnalysis;
using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Analyzers.Transformation;
using RealtimeDebugger.Tests.Architecture.Support;
using static RealtimeDebugger.Tests.Architecture.Support.AnalyzerRunner;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests.Analyzers;

/// <summary>Allowed and forbidden examples of editing the instruction list of a method body (RTD1001) (Analyzer self-tests).</summary>
public class InstructionEditAnalyzerSelfTests
{
    private static readonly InstructionEditAnalyzer Analyzer = new();

    /// <summary>The shapes of the Mono.Cecil types the rule names (the self-tests do not reference the package).</summary>
    private const string CecilShapes = """
        namespace Mono.Collections.Generic
        {
            public class Collection<T>
            {
                public void Add(T item) { }
                public void Clear() { }
                public void Insert(int index, T item) { }
                public bool Remove(T item) => false;
                public void RemoveAt(int index) { }
                public int IndexOf(T item) => 0;
                public bool Contains(T item) => false;
            }
        }

        namespace Mono.Cecil.Cil
        {
            public class Instruction { }

            public class MethodBody
            {
                public Mono.Collections.Generic.Collection<Instruction> Instructions { get; } = new();
                public Mono.Collections.Generic.Collection<string> Names { get; } = new();
            }

            public class ILProcessor
            {
                public void Append(Instruction instruction) { }
                public void InsertBefore(Instruction target, Instruction instruction) { }
                public void InsertAfter(Instruction target, Instruction instruction) { }
                public void Replace(Instruction target, Instruction instruction) { }
                public void Remove(Instruction instruction) { }
            }
        }

        namespace Mono.Cecil.Rocks
        {
            public static class MethodBodyRocks
            {
                public static void SimplifyMacros(this Mono.Cecil.Cil.MethodBody body) { }
                public static void OptimizeMacros(this Mono.Cecil.Cil.MethodBody body) { }
            }
        }

        """;

    [Fact]
    public async Task InstructionEdits_ShouldDistinguish_AppendingFromEditingInTheMiddle()
    {
        const string Allowed = """
            using Mono.Cecil.Cil;
            using Mono.Cecil.Rocks;

            internal static class Sample
            {
                public static void Run(MethodBody body, ILProcessor il, Instruction a)
                {
                    il.Append(a);
                    body.Instructions.Clear();
                    body.Instructions.Add(a);
                    body.SimplifyMacros();
                    body.Names.IndexOf("a");
                }
            }
            """;
        const string Banned = """
            using Mono.Cecil.Cil;
            using Mono.Cecil.Rocks;

            internal static class Sample
            {
                public static void Run(MethodBody body, ILProcessor il, Instruction a, Instruction b)
                {
                    il.InsertBefore(a, b);
                    il.InsertAfter(a, b);
                    il.Replace(a, b);
                    il.Remove(a);
                    body.OptimizeMacros();
                    MethodBodyRocks.OptimizeMacros(body);
                    body.Instructions.IndexOf(a);
                    body.Instructions.Insert(0, a);
                    body.Instructions.Remove(a);
                    body.Instructions.Contains(a);
                }
            }
            """;

        Assert.Empty(await RunOnModuleAsync(Allowed));
        var diagnostics = await RunOnModuleAsync(Banned);
        Assert.Equal(
            [
                "Call to ILProcessor.InsertBefore",
                "Call to ILProcessor.InsertAfter",
                "Call to ILProcessor.Replace",
                "Call to ILProcessor.Remove",
                "Call to MethodBodyRocks.OptimizeMacros",
                "Call to MethodBodyRocks.OptimizeMacros",
                "Call to Collection.IndexOf",
                "Call to Collection.Insert",
                "Call to Collection.Remove",
                "Call to Collection.Contains",
            ],
            diagnostics.Select(Reason));
        Assert.All(diagnostics, diagnostic => Assert.Equal(GovernanceRules.Transformation.LinearInstructionEdits.Id, diagnostic.Id));
    }

    [Fact]
    public async Task InstructionEdits_ShouldIgnore_SameNamedCustomMethods()
    {
        const string Source = """
            using Mono.Cecil.Cil;

            internal static class InstructionChain
            {
                public static void InsertBefore(Instruction target, Instruction instruction) { }
            }

            internal static class Sample
            {
                public static void Run(Instruction a, Instruction b) => InstructionChain.InsertBefore(a, b);
            }
            """;

        Assert.Empty(await RunOnModuleAsync(Source));
    }

    /// <summary>Applied only to modules (a test builds small method bodies with the Cecil APIs as they are).</summary>
    [Fact]
    public async Task InstructionEdits_ShouldIgnore_TestAssemblies()
    {
        const string Source = """
            using Mono.Cecil.Cil;

            internal static class Sample
            {
                public static void Run(ILProcessor il, Instruction a, Instruction b) => il.InsertBefore(a, b);
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync(Analyzer, [(CecilShapes, "CecilShapes.cs"), (Source, "snippet.cs")], TestAssemblyName));
        Assert.Single(await RunOnModuleAsync(Source));
    }

    private static Task<IReadOnlyList<Diagnostic>> RunOnModuleAsync(string source) =>
        AnalyzerRunner.RunAsync(Analyzer, [(CecilShapes, "CecilShapes.cs"), (source, "snippet.cs")], ModuleAssemblyName);
}
