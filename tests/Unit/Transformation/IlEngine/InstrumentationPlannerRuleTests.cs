using RealtimeDebugger.Tests.Fixtures.Transformation;
using Microsoft.CodeAnalysis;
using RealtimeDebugger.Tests.Unit.Transformation.Support;
using RealtimeDebugger.Transformation.Domain.Models.Planning;
using RealtimeDebugger.Transformation.Domain.Services;

namespace RealtimeDebugger.Tests.Unit.Transformation.IlEngine;

/// <summary>Verification of each rule of the plan (the comparison of the whole corpus is in <see cref="InstrumentationPlannerCorpusTests"/>).</summary>
public sealed class InstrumentationPlannerRuleTests
{
    [Fact]
    public void Plan_ShouldNotCaptureLocalsDeclaredLaterInTheBlock()
    {
        var (plan, corpus) = Plan("""
            public class C
            {
                public int M()
                {
                    var first = 1;
                    var second = first + 1;
                    return second;
                }
            }
            """);

        // The local scope in the PDB is the whole block, so second is also in scope, but it is not shown at statements before its first assignment
        Assert.Equal(["this"], VariablesAt(plan, corpus, "var first = 1;"));
        Assert.Equal(["this", "first"], VariablesAt(plan, corpus, "var second = first + 1;"));
        Assert.Equal(["this", "first", "second"], VariablesAt(plan, corpus, "return second;"));
    }

    [Fact]
    public void Plan_ShouldUseFirstPointAsMethodEntry_BraceInDebugAndFirstStatementInRelease()
    {
        const string source = """
            public class C
            {
                public int M(int a)
                {
                    var b = a + 1;
                    return b;
                }
            }
            """;

        var (debug, debugCorpus) = Plan(source, OptimizationLevel.Debug);
        var (release, releaseCorpus) = Plan(source, OptimizationLevel.Release);

        Assert.Equal("{", TextOf(debugCorpus, debug.Statements[EntryOf(debug, "C.M(int)")]));
        Assert.Equal("var b = a + 1;", TextOf(releaseCorpus, release.Statements[EntryOf(release, "C.M(int)")]));
    }

    private const string TwoConstructors = """
        public class Base
        {
            public Base(int x) { }
        }

        public class C : Base
        {
            private int _counter = Seed();

            public C() : base(1)
            {
                _counter++;
            }

            public C(int start) : base(start)
            {
                _counter += start;
            }

            private static int Seed() => 1;
        }
        """;

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Plan_ShouldShareInitializerAcrossConstructors_AsOneStatementWithoutMethod(OptimizationLevel optimization)
    {
        var (plan, corpus) = Plan(TwoConstructors, optimization);

        var initializer = Assert.Single(plan.Statements, statement => TextOf(corpus, statement) == "private int _counter = Seed();");
        Assert.Equal(2, initializer.Sites.Select(site => site.MethodToken).Distinct().Count());
        Assert.Equal(-1, initializer.MethodIndex);
        // The parameter start of C(int) is not in C(), so it drops out of the common part, and this is still under construction, so it is not shown
        Assert.Empty(initializer.Locals);
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Plan_ShouldNotCaptureThis_BeforeBaseCallOfClass(OptimizationLevel optimization)
    {
        var (plan, corpus) = Plan("""
            public class C
            {
                private int _counter = 1;

                public C(int start)
                {
                    _counter += start;
                }
            }

            public struct S
            {
                private int _value = 1;

                public S()
                {
                }
            }
            """, optimization);

        Assert.Equal(["start"], VariablesAt(plan, corpus, "private int _counter = 1;"));
        Assert.Equal(["start"], VariablesAt(plan, corpus, "public C(int start)"));
        Assert.Equal(["this", "start"], VariablesAt(plan, corpus, "_counter += start;"));
        // A struct has no base ctor and is never under construction, so this is shown even at initializers
        Assert.Equal(["this"], VariablesAt(plan, corpus, "private int _value = 1;"));
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Plan_ShouldMakeBaseCallTheConstructorEntry(OptimizationLevel optimization)
    {
        var (plan, corpus) = Plan(TwoConstructors, optimization);

        Assert.Equal("base(1)", TextOf(corpus, plan.Statements[EntryOf(plan, "C.C()")]));
        Assert.Equal("base(start)", TextOf(corpus, plan.Statements[EntryOf(plan, "C.C(int)")]));
    }

    [Fact]
    public void Plan_ShouldNotPutInitializerIntoConstructor_EvenWithSingleConstructor()
    {
        var (plan, corpus) = Plan("""
            public class C
            {
                private int _counter = 1;

                public C(int start)
                {
                    _counter += start;
                }
            }
            """);

        var initializer = Assert.Single(plan.Statements, statement => TextOf(corpus, statement) == "private int _counter = 1;");
        Assert.Single(initializer.Sites);
        Assert.Equal(-1, initializer.MethodIndex);
        Assert.Equal("public C(int start)", TextOf(corpus, plan.Statements[EntryOf(plan, "C.C(int)")]));
    }

    [Fact]
    public void Plan_ShouldMakeStatementsOfAutoPropertyAccessorsAndRecordMembers()
    {
        var (plan, corpus) = Plan("""
            public record Person(string Name)
            {
                public int Age { get; set; }

                public string Describe()
                {
                    return Name;
                }
            }
            """);

        // Accessors of auto-properties and the copy ctor of a record have points, so they are statements (VS can also place breakpoints there). Equals, ToString, and the like have no points
        var methods = plan.Documents.SelectMany(document => document.Methods).Select(method => method.MethodName).ToList();
        Assert.Equal(
            ["Person.Person(Person)", "Person.Person(string)", "Person.Name.get", "Person.Name.init", "Person.Age.get", "Person.Age.set", "Person.Describe()"],
            methods);
        Assert.Equal("get;", TextOf(corpus, plan.Statements[EntryOf(plan, "Person.Age.get")]));
        Assert.Equal("set;", TextOf(corpus, plan.Statements[EntryOf(plan, "Person.Age.set")]));

        // For a positional property, get and init are statements per method even with the same span (which one ran is known, and value is visible in init)
        var name = plan.Statements.Where(statement => TextOf(corpus, statement) == "string Name").ToList();
        Assert.Equal(2, name.Count);
        Assert.All(name, statement => Assert.Single(statement.Sites));
        Assert.Equal([EntryOf(plan, "Person.Name.get"), EntryOf(plan, "Person.Name.init")], name.Select(statement => statement.StatementId));
        Assert.Equal(["this"], name[0].Locals.Select(variable => variable.Name));
        Assert.Equal(["this", "value"], name[1].Locals.Select(variable => variable.Name));
    }

    [Fact]
    public void Plan_ShouldNotTrimPrimaryConstructor_AtRecordAccessorsInside()
    {
        var (plan, corpus) = Plan("""
            public record User(
                int Id,
                string Name);
            """);

        // The getter and init are not code inside the primary ctor, but sibling methods made from the same declaration. The span of the primary ctor is up to `)` (it remains as nesting)
        var constructor = plan.Statements[EntryOf(plan, "User.User(int, string)")];
        Assert.Equal((1, 15, 3, 17), (constructor.Span.StartLine, constructor.Span.StartColumn, constructor.Span.EndLine, constructor.Span.EndColumn));
        Assert.Equal("int Id", TextOf(corpus, plan.Statements[EntryOf(plan, "User.Id.get")]));
    }

    [Fact]
    public void Plan_ShouldTrimSpansBeforeAsyncLambdaBodies()
    {
        var (plan, _) = Plan("""
            public class C
            {
                public void M()
                {
                    System.Func<System.Threading.Tasks.Task> f = async () =>
                    {
                        await System.Threading.Tasks.Task.Yield();
                    };
                }
            }
            """);

        // The body of an async lambda is in MoveNext of the state machine, but it is a lambda body, so the outer statement is cut
        Assert.Contains("5:9-6:1", plan.Statements.Select(SpanOf));
    }

    [Fact]
    public void Plan_ShouldTrimSpansBeforeLambdaBodies_InTopLevelStatements()
    {
        var (plan, _) = Plan(
            new Dictionary<string, string>
            {
                ["Program.cs"] = """
                    System.Func<int, int> f = x =>
                    {
                        return x + 1;
                    };
                    System.Console.WriteLine(f(1));
                    """,
            },
            OptimizationLevel.Debug,
            OutputKind.ConsoleApplication);

        // A lambda in top-level statements is not resolved to an enclosing method (neither belongs to a method), but it is a lambda body, so the statement is cut
        Assert.Contains("1:1-2:1", plan.Statements.Select(SpanOf));
    }

    [Fact]
    public void Plan_ShouldCaptureValueInAutoPropertySetter()
    {
        var (plan, corpus) = Plan("""
            public class C
            {
                public int Score { get; set; }
            }
            """);

        Assert.Equal(["this"], VariablesAt(plan, corpus, "get;"));
        Assert.Equal(["this", "value"], VariablesAt(plan, corpus, "set;"));
    }

    [Fact]
    public void Plan_ShouldNotInstrumentDocumentsUnderExcludedDirectories()
    {
        var (plan, corpus) = Plan(new Dictionary<string, string>
        {
            ["A.cs"] = "public class A { public int M() { return 1; } }",
            [Path.Combine("obj", "Generated.g.cs")] = "public class G { public int M() { return 2; } }",
        });

        Assert.Equal(["A.cs"], plan.Documents.Select(document => Path.GetRelativePath(corpus.ProjectDirectory, document.AbsolutePath)));
    }

    [Fact]
    public void Plan_ShouldNotInstrumentDocumentsThatAreNotOnDisk()
    {
        var corpus = IlEngineHarness.Compile(new Dictionary<string, string>
        {
            ["A.cs"] = "public class A { public int M() { return 1; } }",
            ["B.cs"] = "public class B { public int M() { return 2; } }",
        }, OptimizationLevel.Debug);
        using var inspector = new RealtimeDebugger.Transformation.Infrastructure.Assemblies.ReferenceAssemblyTypeInspector(IlEngineHarness.ReferencePaths);
        using var assembly = new CompiledAssembly(corpus.Assembly, corpus.Pdb);

        var plan = new InstrumentationPlanner(new OnlyFileSystem("A.cs"), inspector).Plan(assembly, IlEngineHarness.Policy(corpus));

        Assert.Equal(["A.cs"], plan.Documents.Select(document => Path.GetFileName(document.AbsolutePath)));
    }

    [Fact]
    public void Plan_ShouldNumberStatementsInSourceOrder_WithLambdaBodiesInTheEnclosingMethod()
    {
        var (plan, corpus) = Plan("""
            public class C
            {
                public int M(int a)
                {
                    System.Func<int, int> f = x => x + a;
                    return f(1);
                }
            }
            """);

        var ordered = plan.Statements.Select(statement => TextOf(corpus, statement)).ToList();
        // The span of a statement that contains a lambda is cut just before the lambda body (the body is a separate nested statement)
        Assert.Equal(["{", "System.Func<int, int> f = x => ", "x + a", "return f(1);", "}"], ordered);
        Assert.Single(plan.Documents.Single().Methods);
        Assert.All(plan.Statements, statement => Assert.Equal(0, statement.MethodIndex));
        // Only captured variables are visible in the lambda body (the outer this is not captured, so it is not visible)
        Assert.Equal(["x", "a"], VariablesAt(plan, corpus, "x + a"));
    }

    [Fact]
    public void Plan_ShouldTrimSpansBeforeInnerStatements_SoLambdaBodiesAreNotPaintedByTheDeclaration()
    {
        var (plan, _) = Plan("""
            public class C
            {
                public int M(int a)
                {
                    System.Func<int, int> f = x =>
                    {
                        return x + a;
                    };
                    var g = a switch { 0 => "zero", _ => "many" };
                    return f(1);
                }
            }
            """);

        static string Span(RealtimeDebugger.Transformation.Domain.Models.Planning.PlannedStatement statement) =>
            $"{statement.Span.StartLine}:{statement.Span.StartColumn}-{statement.Span.EndLine}:{statement.Span.EndColumn}";
        var spans = plan.Statements.Select(Span).ToList();

        // A statement that contains a lambda is cut at column 1 of the line with the `{` of the body (the body lines are not painted in the color of this statement). The statements of the body stay as they are
        Assert.Contains("5:9-6:1", spans);
        Assert.Contains("6:9-6:10", spans);
        Assert.Contains("7:13-7:26", spans);
        // If an inner statement (an arm of a switch expression) starts on the same line, it is cut just before that
        Assert.Contains(spans, span => span.StartsWith("9:9-9:", StringComparison.Ordinal) && !span.EndsWith("9:55", StringComparison.Ordinal));
    }

    [Fact]
    public void Plan_ShouldPutTopLevelStatementsOutsideMethods_AndSeeArgs()
    {
        var (plan, corpus) = Plan(
            new Dictionary<string, string>
            {
                ["Program.cs"] = """
                    await System.Threading.Tasks.Task.Yield();
                    var count = args.Length;
                    System.Console.WriteLine(count);
                    """,
            },
            OptimizationLevel.Debug,
            OutputKind.ConsoleApplication);

        Assert.All(plan.Statements, statement => Assert.Equal(-1, statement.MethodIndex));
        Assert.Equal(["args", "count"], VariablesAt(plan, corpus, "System.Console.WriteLine(count);"));
    }

    [Fact]
    public void Plan_ShouldDropByRefLikeVariables_AndCountThoseThatCannotBeChecked()
    {
        const string source = """
            public class C
            {
                public int M(int[] data)
                {
                    System.Span<int> span = data;
                    var length = span.Length;
                    var value = System.DateTime.Now;
                    return length + value.Day;
                }
            }
            """;
        var corpus = IlEngineHarness.Compile(new Dictionary<string, string> { ["C.cs"] = source }, OptimizationLevel.Debug);

        var known = IlEngineHarness.Plan(corpus);
        var unknown = IlEngineHarness.Plan(corpus, new UnknownReferencedTypes());

        Assert.Equal(["this", "data", "length", "value"], VariablesAt(known, corpus, "return length + value.Day;"));
        Assert.Equal(0, known.DroppedVariableCount);
        // A value type of a reference assembly that cannot be checked is dropped (boxing a ref struct breaks at run time, so this is the safe side)
        Assert.Equal(["this", "data", "length"], VariablesAt(unknown, corpus, "return length + value.Day;"));
        Assert.True(unknown.DroppedVariableCount > 0);
    }

    [Fact]
    public void Plan_ShouldReadChecksumFromPdb()
    {
        var (plan, _) = Plan("public class C { public void M() { } }");

        Assert.NotNull(plan.Documents.Single().Sha256);
    }

    private static (InstrumentationPlan Plan, CompiledCorpus Corpus) Plan(string source, OptimizationLevel optimization = OptimizationLevel.Debug) =>
        Plan(new Dictionary<string, string> { ["C.cs"] = source }, optimization);

    private static (InstrumentationPlan Plan, CompiledCorpus Corpus) Plan(
        IReadOnlyDictionary<string, string> sources,
        OptimizationLevel optimization = OptimizationLevel.Debug,
        OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary)
    {
        var corpus = IlEngineHarness.Compile(sources, optimization, outputKind);
        return (IlEngineHarness.Plan(corpus), corpus);
    }

    private static string SpanOf(PlannedStatement statement) =>
        $"{statement.Span.StartLine}:{statement.Span.StartColumn}-{statement.Span.EndLine}:{statement.Span.EndColumn}";

    private static string[] VariablesAt(InstrumentationPlan plan, CompiledCorpus corpus, string statementText) =>
        [.. plan.Statements.Single(statement => TextOf(corpus, statement) == statementText).Locals.Select(variable => variable.Name)];

    private static int EntryOf(InstrumentationPlan plan, string methodName) =>
        plan.Documents.SelectMany(document => document.Methods).Single(method => method.MethodName == methodName).EntryStatementId;

    /// <summary>The source of the span of a statement (for multiple lines, the first line from the start of the span). Used in tests whose corpus has one document.</summary>
    private static string TextOf(CompiledCorpus corpus, PlannedStatement statement)
    {
        var lines = corpus.Sources.Values.Single().Replace("\r\n", "\n").Split('\n');
        var span = statement.Span;
        return span.StartLine != span.EndLine
            ? lines[span.StartLine - 1][(span.StartColumn - 1)..].Trim()
            : lines[span.StartLine - 1][(span.StartColumn - 1)..(span.EndColumn - 1)];
    }

    /// <summary>Cannot check any type of the reference assemblies.</summary>
    private sealed class UnknownReferencedTypes : IReferencedTypeInspector
    {
        public bool? IsByRefLike(string assemblyName, string fullName) => null;
    }

    private sealed class OnlyFileSystem(string fileName) : ISourceFileSystem
    {
        public bool Exists(string absolutePath) => Path.GetFileName(absolutePath) == fileName;

        public byte[] ReadAllBytes(string absolutePath) => [];
    }
}
