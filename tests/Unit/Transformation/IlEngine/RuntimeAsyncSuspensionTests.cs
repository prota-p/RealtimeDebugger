using Microsoft.CodeAnalysis;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using RealtimeDebugger.Tests.Fixtures.Transformation;

namespace RealtimeDebugger.Tests.Unit.Transformation.IlEngine;

/// <summary>
/// Verifies the wrapper of runtime async methods and the shape of the IL inserted before and after the suspension markers (calls to <c>AsyncHelpers</c>).
/// </summary>
/// <remarks>
/// Unit tests run on net10.0 and cannot execute runtime async IL. So code that calls <c>AsyncHelpers</c> from synchronous methods is written in C#,
/// converted with Cecil to the runtime async form before rewriting (the implementation flag Async; the declared return is Task / ValueTask), and the inserted IL is read (not run).
/// The behavior is checked by the integration tests (RuntimeAsyncApp).
/// </remarks>
public sealed class RuntimeAsyncSuspensionTests
{
    // The type of the first parameter of each method is the declared return type when it is made runtime async
    private const string Source = """
        #pragma warning disable
        using System.Runtime.CompilerServices;

        namespace Corpus;

        public interface ISource
        {
            Task<int> Get();
        }

        public class Shapes
        {
            public int Fused(Task<int> declared, Task<int> t)
            {
                var v = AsyncHelpers.Await(Source(t));
                return v + 1;
            }

            public void Plain(Task declared, Task t)
            {
                AsyncHelpers.Await(t);
                Leaf();
            }

            public void Awaiter(Task declared, Task t)
            {
                AsyncHelpers.AwaitAwaiter(t.GetAwaiter());
                Leaf();
            }

            public void UnsafeAwaiter(Task declared, Task t)
            {
                var awaiter = t.GetAwaiter();
                AsyncHelpers.UnsafeAwaitAwaiter(awaiter);
                Leaf();
            }

            public int Ternary(Task<int> declared, bool c, Task<int> a, Task<int> b)
            {
                var v = AsyncHelpers.Await(c ? Source(a) : Source(b));
                return v;
            }

            public int Constrained<T>(Task<int> declared, T source)
                where T : ISource
            {
                var v = AsyncHelpers.Await(source.Get());
                return v;
            }

            public int Catching(Task<int> declared, Task<int> t)
            {
                try
                {
                    return AsyncHelpers.Await(Source(t));
                }
                catch (InvalidOperationException)
                {
                    return -1;
                }
            }

            public int Value(ValueTask<int> declared, ValueTask<int> t)
            {
                var v = AsyncHelpers.Await(t);
                return v;
            }

            public static Task<int> Source(Task<int> t) => t;

            public static void Leaf()
            {
            }
        }
        """;

    private static readonly string[] Resume = ["ldloca own", "ldc.i4", "ldsfld", "call ResumeExecutionNode", "stloc token"];
    private static readonly string[] Exit = ["ldloc token", "call ExitExecutionNode", "ldnull", "stloc token"];

    [Fact]
    public void FusedCallAndAwait_ShouldSplitIntoTwoPaths_KeepingTheNullPathAdjacent()
    {
        var method = Instrument("Fused");

        // On the null path the call and Await are adjacent, and on the non-null path the current node is restored between the duplicated call and Await. Both join at the "after" part
        AssertContainsInOrder(Render(method), ["ldloc token", "brtrue", "call Source", "call Await", "br", "call Source", .. Exit, "call Await", .. Resume]);
        var join = method.Body.Instructions.Single(instruction => instruction.OpCode == OpCodes.Br && Render(method, instruction.Next) == "call Source");
        Assert.Equal("ldloca own", Render(method, (Instruction)join.Operand));
        Assert.Equal("call Await", Render(method, ((Instruction)join.Operand).Previous));
    }

    [Theory]
    [InlineData("Plain", "Await")]
    [InlineData("Awaiter", "AwaitAwaiter")]
    [InlineData("UnsafeAwaiter", "UnsafeAwaitAwaiter")]
    [InlineData("Constrained", "Await")]
    [InlineData("Ternary", "Await")]
    public void OtherMarkers_ShouldBeOnePath_ExitingRightBeforeTheMarker(string methodName, string marker)
    {
        var method = Instrument(methodName);

        // One path: restores just before the marker and swaps just after it (the call is not duplicated)
        AssertContainsInOrder(Render(method), ["ldloc token", "brfalse", .. Exit, $"call {marker}", .. Resume]);
        Assert.Single(Render(method), rendered => rendered == $"call {marker}");
        var markerCall = method.Body.Instructions.Single(instruction => Render(method, instruction) == $"call {marker}");
        // Only the inserted "skip if token is null" branch points at the marker (branches that joined at the marker from other paths go to the start of the insertion)
        var branchesToMarker = method.Body.Instructions.Where(instruction => instruction.Operand == markerCall).ToList();
        Assert.Equal(["brfalse"], branchesToMarker.Select(branch => Render(method, branch)));
        Assert.Equal("ldloc token", Render(method, branchesToMarker[0].Previous));
    }

    [Fact]
    public void BranchThatJoinedAtTheMarker_ShouldBeRetargetedToTheExit()
    {
        var method = Instrument("Ternary");

        // One path of c ? Source(a) : Source(b) jumped to the marker and joined there. It is retargeted to the start of the inserted "before" part
        var exitStart = method.Body.Instructions.Single(instruction => Render(method, instruction) == "brfalse" && instruction.Operand is Instruction target && Render(method, target) == "call Await").Previous;
        Assert.Contains(method.Body.Instructions, instruction => instruction.OpCode == OpCodes.Br && instruction.Operand == exitStart);
    }

    [Fact]
    public void HandlerStart_ShouldResumeWhenTheAwaitThrewAfterTheExit()
    {
        var method = Instrument("Catching");

        // Only when resumed by an exception (past the marker, with token null), the resume entry is called (the decision to make a node if there is none is also inside the entry). The end of try is also aligned with the start of the handler
        var handler = Assert.Single(method.Body.ExceptionHandlers, candidate => candidate.HandlerType == ExceptionHandlerType.Catch);
        var start = Render(method).Skip(method.Body.Instructions.IndexOf(handler.HandlerStart)).Take(7);
        Assert.Equal(["ldloc token", "brtrue", "ldloca own", "ldc.i4", "ldsfld", "call ResumeExecutionNode", "stloc token"], start);
        Assert.Same(handler.HandlerStart, handler.TryEnd);
    }

    [Theory]
    [InlineData("Fused", "System.Int32")]
    [InlineData("Value", "System.Int32")]
    [InlineData("Plain", null)]
    public void Wrap_ShouldReturnTheAwaitedValue_NotTheDeclaredTask(string methodName, string? returned)
    {
        var method = Instrument(methodName);

        // The wrapper puts the return value in a local and returns it after finally. What runtime async IL returns is the content of Task / ValueTask
        var instructions = method.Body.Instructions;
        Assert.Equal(OpCodes.Ret, instructions[^1].OpCode);
        var loaded = instructions[^2].Operand as VariableDefinition;
        Assert.Equal(returned, loaded?.VariableType.FullName);
    }

    private static MethodDefinition Instrument(string methodName)
    {
        var corpus = IlEngineHarness.Compile(new Dictionary<string, string> { ["Shapes.cs"] = Source }, OptimizationLevel.Release);
        var (assembly, pdb) = ToRuntimeAsync(corpus);
        var result = IlEngineHarness.Instrument(assembly, pdb, corpus);
        var module = ModuleDefinition.ReadModule(new MemoryStream(result.AssemblyImage!));
        var method = module.GetType("Corpus.Shapes").Methods.Single(candidate => candidate.Name == methodName);
        method.Body.SimplifyMacros();
        return method;
    }

    /// <summary>Turns the methods of <c>Shapes</c> that have parameters into the runtime async form: sets the implementation flag Async and makes the declared return the type of the first parameter (the body stays as it is).</summary>
    private static (byte[] Assembly, byte[] Pdb) ToRuntimeAsync(CompiledCorpus corpus)
    {
        using var module = ModuleDefinition.ReadModule(new MemoryStream(corpus.Assembly), new ReaderParameters
        {
            ReadSymbols = true,
            SymbolStream = new MemoryStream(corpus.Pdb),
            SymbolReaderProvider = new PortablePdbReaderProvider(),
        });
        foreach (var method in module.GetType("Corpus.Shapes").Methods.Where(method => !method.IsStatic && !method.IsConstructor))
        {
            method.ImplAttributes |= (MethodImplAttributes)0x2000;
            method.ReturnType = method.Parameters[0].ParameterType;
        }

        using var assembly = new MemoryStream();
        using var pdb = new MemoryStream();
        module.Write(assembly, new WriterParameters { WriteSymbols = true, SymbolStream = pdb, SymbolWriterProvider = new PortablePdbWriterProvider() });
        return (assembly.ToArray(), pdb.ToArray());
    }

    private static List<string> Render(MethodDefinition method) => [.. method.Body.Instructions.Select(instruction => Render(method, instruction))];

    /// <summary>Turns an instruction into readable text: the method name for calls, names for the locals of the wrapper's token and own node, and the name without the short form for branches.</summary>
    private static string Render(MethodDefinition method, Instruction instruction)
    {
        var instructions = method.Body.Instructions;
        var enter = instructions.Single(candidate => candidate.Operand is MethodReference { Name: "EnterExecutionNodeWithOwnNode" });
        var token = (VariableDefinition)enter.Next.Operand;
        var own = (VariableDefinition)enter.Previous.Operand;
        var name = instruction.OpCode.Name;
        return instruction.Operand switch
        {
            MethodReference callee => $"{name} {callee.Name}",
            VariableDefinition variable when variable == token => $"{name} token",
            VariableDefinition variable when variable == own => $"{name} own",
            _ => name,
        };
    }

    private static void AssertContainsInOrder(IReadOnlyList<string> rendered, string[] expected)
    {
        var found = Enumerable.Range(0, rendered.Count - expected.Length + 1).Any(start => rendered.Skip(start).Take(expected.Length).SequenceEqual(expected));
        Assert.True(found, $"expected run:\n  {string.Join("\n  ", expected)}\nactual:\n  {string.Join("\n  ", rendered)}");
    }
}
