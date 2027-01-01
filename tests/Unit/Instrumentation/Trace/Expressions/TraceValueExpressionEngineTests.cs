using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using TraceValueExpressionCompilationResult = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationResult;
using TraceValueExpressionCompilationStatus = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationStatus;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using System.Linq.Expressions;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace.Expressions;

public sealed class TraceValueExpressionEngineTests
{
    private static readonly TraceValueExpressionCompiler Compiler =
        new(new ClrTypeNameResolver());

    private static ExpressionScopeVariable Var(string name, Type staticType) => ExpressionScopeVariable.Resolved(name, staticType);

    private static ExpressionScopeVariable UnresolvedVar(string name) =>
        ExpressionScopeVariable.Unresolved(name, $"variable '{name}' has no static type.");

    // The mock types are nested, so their C# type names are written from the outer type.
    private const string GridKeyName = "RealtimeDebugger.Tests.Unit.Instrumentation.Trace.Expressions.TraceValueExpressionEngineTests.GridKey";

    private static SampleOrder CreateOrder() => new()
    {
        Person = new SamplePerson { Name = "Alice" },
        Cells = new Dictionary<GridKey, Cell>
        {
            [new GridKey(10, 20)] = new Cell { Value = "occupied" }
        }
    };

    [Fact]
    public void Compile_ShouldEvaluateMultiStepMemberAccess()
    {
        var result = Compiler.Compile(3, "order.Person.Name", [Var("order", typeof(SampleOrder))]);

        Assert.True(result.IsAccepted);
        var evaluation = result.Compiled!.Evaluate([CreateOrder()]);
        Assert.Equal(TraceValueEvaluationStatus.Ok, evaluation.Status);
        Assert.Equal("Alice", evaluation.Value);
    }

    [Fact]
    public void Compile_ShouldEvaluatePrimitiveRootVariable()
    {
        var result = Compiler.Compile(3, "count", [Var("count", typeof(int))]);

        Assert.True(result.IsAccepted);
        var evaluation = result.Compiled!.Evaluate([42]);
        Assert.Equal(TraceValueEvaluationStatus.Ok, evaluation.Status);
        Assert.Equal(42, evaluation.Value);
    }

    [Fact]
    public void Compile_ShouldEvaluateCompositeKeyIndexer_WithNewOfTheKeyType()
    {
        var result = Compiler.Compile(3, $"order.Cells[new {GridKeyName}(10, 20)].Value", [Var("order", typeof(SampleOrder))]);

        Assert.True(result.IsAccepted);
        var evaluation = result.Compiled!.Evaluate([CreateOrder()]);
        Assert.Equal(TraceValueEvaluationStatus.Ok, evaluation.Status);
        Assert.Equal("occupied", evaluation.Value);
    }

    [Fact]
    public void Compile_ShouldAcceptMethodCalls_ConversionOperatorsAndNonPublicConstructors()
    {
        // There is no validation that restricts expressions: method calls, conversions a type defines, and non-public ctors are also accepted in any form that can be written in C#.
        var hidden = typeof(Hidden).FullName!.Replace('+', '.');

        Assert.True(Compiler.Compile(3, "order.Person.Name.Trim()", [Var("order", typeof(SampleOrder))]).IsAccepted);
        Assert.True(Compiler.Compile(3, "(double)c", [Var("c", typeof(Celsius))]).IsAccepted);
        Assert.True(Compiler.Compile(3, $"new {hidden}()", [Var("c", typeof(Celsius))]).IsAccepted);
    }

    private sealed class Hidden
    {
        private Hidden()
        {
        }
    }

    private readonly struct Celsius(double degrees)
    {
        public static explicit operator double(Celsius celsius) => celsius._degrees;

        private readonly double _degrees = degrees;
    }

    [Fact]
    public void Compile_ShouldRejectUnknownVariable()
    {
        var result = Compiler.Compile(3, "missing.Name", [Var("order", typeof(SampleOrder))]);

        Assert.Equal(TraceValueExpressionCompilationStatus.UnknownVariable, result.Status);
        Assert.Contains("missing", result.ErrorSummary);
    }

    [Fact]
    public void Compile_ShouldRejectNewOfUnqualifiedTypeName_AsTypeUnresolved()
    {
        // The usings of the place where the expression is written do not apply (the same as for casts). Type names are written from the namespace.
        var result = Compiler.Compile(3, "order.Cells[new GridKey(10, 20)].Value", [Var("order", typeof(SampleOrder))]);

        Assert.Equal(TraceValueExpressionCompilationStatus.TypeUnresolved, result.Status);
        Assert.Contains("GridKey", result.ErrorSummary);
    }

    [Fact]
    public void Compile_ShouldRejectTypeUnresolvedVariable_OnlyWhenReferenced()
    {
        var scope = new[] { Var("order", typeof(SampleOrder)), UnresolvedVar("anon") };

        var referencing = Compiler.Compile(3, "anon.Value", scope);
        Assert.Equal(TraceValueExpressionCompilationStatus.TypeUnresolved, referencing.Status);
        Assert.Contains("anon", referencing.ErrorSummary);

        // A variable with an unresolved type in the scope does not block compiling an expression that does not reference it.
        var notReferencing = Compiler.Compile(3, "order.Person.Name", scope);
        Assert.True(notReferencing.IsAccepted);
    }

    [Fact]
    public void Compile_ShouldRejectNewOfUnresolvableType()
    {
        var result = Compiler.Compile(3, "order.Cells[new No.Such.Type(1)].Value", [Var("order", typeof(SampleOrder))]);

        Assert.Equal(TraceValueExpressionCompilationStatus.TypeUnresolved, result.Status);
        Assert.Contains("No.Such.Type", result.ErrorSummary);
    }

    [Fact]
    public void Compile_ShouldRejectInvalidMemberAccess_AsParseError()
    {
        var result = Compiler.Compile(3, "order.NoSuchMember", [Var("order", typeof(SampleOrder))]);

        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, result.Status);
        Assert.NotEmpty(result.ErrorSummary);
    }

    [Fact]
    public void Compile_ShouldRejectEmptyExpression_AsParseError()
    {
        var result = Compiler.Compile(3, "   ", [Var("order", typeof(SampleOrder))]);

        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, result.Status);
    }

    [Fact]
    public void Evaluate_ShouldReturnOkWithNull_WhenFinalValueIsNull()
    {
        var result = Compiler.Compile(3, "person.Note", [Var("person", typeof(SamplePerson))]);

        Assert.True(result.IsAccepted);
        var evaluation = result.Compiled!.Evaluate([new SamplePerson { Name = "Alice" }]);
        Assert.Equal(TraceValueEvaluationStatus.Ok, evaluation.Status);
        Assert.Null(evaluation.Value);
    }

    [Fact]
    public void Evaluate_ShouldReturnIntermediateNull_WhenPathContainsNull()
    {
        var result = Compiler.Compile(3, "order.Person.Name", [Var("order", typeof(SampleOrder))]);

        Assert.True(result.IsAccepted);
        var order = new SampleOrder { Person = null, Cells = new Dictionary<GridKey, Cell>() };
        var evaluation = result.Compiled!.Evaluate([order]);
        Assert.Equal(TraceValueEvaluationStatus.IntermediateNull, evaluation.Status);
        Assert.NotEmpty(evaluation.Detail);
    }

    [Fact]
    public void Evaluate_ShouldReturnKeyNotFound_WhenDictionaryKeyIsMissing()
    {
        var result = Compiler.Compile(3, $"order.Cells[new {GridKeyName}(9, 9)].Value", [Var("order", typeof(SampleOrder))]);

        Assert.True(result.IsAccepted);
        var evaluation = result.Compiled!.Evaluate([CreateOrder()]);
        Assert.Equal(TraceValueEvaluationStatus.KeyNotFound, evaluation.Status);
    }

    [Fact]
    public void Evaluate_ShouldReturnEvaluationThrew_WhenGetterThrows()
    {
        var result = Compiler.Compile(3, "bomb.Boom", [Var("bomb", typeof(ThrowingValue))]);

        Assert.True(result.IsAccepted);
        var evaluation = result.Compiled!.Evaluate([new ThrowingValue()]);
        Assert.Equal(TraceValueEvaluationStatus.EvaluationThrew, evaluation.Status);
        Assert.Contains("InvalidOperationException", evaluation.Detail);
    }

    [Fact]
    public void Registry_ShouldReuseCompiledEntries_AndEvictRemovedOnes()
    {
        var registry = new WatchExpressionRegistry(statementCount: 10);
        var scope = new[] { Var("order", typeof(SampleOrder)) };
        var compileCount = 0;

        TraceValueExpressionCompilationResult Compile(WatchExpressionRequest entry)
        {
            compileCount++;
            return Compiler.Compile(entry.StatementId, entry.Expression, scope);
        }

        var entryA = new WatchExpressionRequest(3, "order.Person.Name");
        var entryB = new WatchExpressionRequest(3, "order.Person.Note");

        registry.ApplySnapshot([entryA, entryB], Compile);
        Assert.Equal(2, compileCount);

        // Bulk resend: entries without changes are not recompiled.
        var resent = registry.ApplySnapshot([entryA, entryB], Compile);
        Assert.Equal(2, compileCount);
        Assert.All(resent, result => Assert.True(result.IsAccepted));

        // Removing an entry also discards its cache (the cache is not append-only).
        registry.ApplySnapshot([entryA], Compile);
        Assert.Equal(2, compileCount);

        registry.ApplySnapshot([entryA, entryB], Compile);
        Assert.Equal(3, compileCount);
    }

    [Fact]
    public void Registry_ShouldRejectOutOfRangeStatement_AndKeepStreamConfigurable()
    {
        var registry = new WatchExpressionRegistry(statementCount: 10);
        var scope = new[] { Var("order", typeof(SampleOrder)) };

        var results = registry.ApplySnapshot(
            [new WatchExpressionRequest(999, "order.Person.Name"), new WatchExpressionRequest(3, "order.Person.Name")],
            entry => Compiler.Compile(entry.StatementId, entry.Expression, scope));

        Assert.Collection(results,
            result =>
            {
                Assert.Equal(TraceValueExpressionCompilationStatus.Error, result.Status);
                Assert.Contains("outside", result.ErrorSummary);
            },
            result => Assert.True(result.IsAccepted));

        Assert.Null(registry.GetWatchExpressions(999));
        Assert.NotNull(registry.GetWatchExpressions(3));
    }

    // ==== Mock types of the observed code ====

    private sealed class SampleOrder
    {
        public SamplePerson? Person { get; init; }

        public required Dictionary<GridKey, Cell> Cells { get; init; }
    }

    private sealed class SamplePerson
    {
        public required string Name { get; init; }

        public string? Note { get; init; }
    }

    private sealed class Cell
    {
        public required string Value { get; init; }
    }

    private readonly record struct GridKey(int X, int Y);

    private sealed class ThrowingValue
    {
        public int Boom => throw new InvalidOperationException("boom");
    }
}
