using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;
using TraceValueExpressionCompilationStatus = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationStatus;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Inspect;

public sealed class TraceValueInspectionServiceTests
{
    private static readonly TraceValueExpressionCompiler ExpressionCompiler =
        DebuggeeRuntimeGraphFactory.CreateExpressionCompiler();


    [Fact]
    public void Inspect_ShouldReturnDepthOneChildren_ForCachedRootVariable()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(SimpleTarget)));
        SeedCachedInstance(projectState, new SimpleTarget());
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var result = Inspect(projectState, "p", service);

        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.Equal(string.Empty, result.ErrorSummary);
        Assert.NotNull(result.CompilationResult);
        Assert.True(result.CompilationResult!.IsAccepted);
        Assert.True(result.Result.HasValue);
        Assert.Equal("p", result.Result.Value.Name);
        Assert.Collection(result.Result.Value.Children,
            child =>
            {
                Assert.Equal("Count", child.Name);
                Assert.Equal("System.Int32", child.TypeName);
                Assert.Equal("42", child.Summary);
                Assert.Equal(TraceValueKind.Primitive, child.Kind);
            },
            child =>
            {
                Assert.Equal("Message", child.Name);
                Assert.Equal("System.String", child.TypeName);
                Assert.Equal("hello", child.Summary);
                Assert.Equal(TraceValueKind.String, child.Kind);
            },
            child =>
            {
                Assert.Equal("MissingText", child.Name);
                Assert.Equal(string.Empty, child.TypeName);
                Assert.Equal("null", child.Summary);
                Assert.Equal(TraceValueKind.Null, child.Kind);
            },
            child =>
            {
                Assert.Equal("Threshold", child.Name);
                Assert.Equal("System.Int32", child.TypeName);
                Assert.Equal("7", child.Summary);
                Assert.Equal(TraceValueKind.Primitive, child.Kind);
            });
    }

    [Fact]
    public void Inspect_ShouldReturnCompileRejection_ForUnknownMemberExpression()
    {
        // General expressions go through the compiler shared with Watch Expression. An unresolved member is a compile rejection,
        // and the request itself was handled, so InspectResponseStatus stays Success and CompilationResult expresses the rejection.
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(SimpleTarget)));
        SeedCachedInstance(projectState, new SimpleTarget());
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var result = Inspect(projectState, "p.Child", service);

        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.NotNull(result.CompilationResult);
        Assert.False(result.CompilationResult!.IsAccepted);
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, result.CompilationResult.Status);
        Assert.Null(result.Result);
    }

    [Fact]
    public void Inspect_ShouldReturnCacheMiss_WhenNoInstanceIsCached()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(SimpleTarget)));
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var result = Inspect(projectState, "p", service);

        Assert.Equal(TraceValueInspectionStatus.CacheMiss, result.Status);
        Assert.NotEmpty(result.ErrorSummary);
        Assert.Null(result.CompilationResult);
        Assert.Null(result.Result);
    }

    [Theory]
    [InlineData(3, "unknown")]
    [InlineData(99, "p")]
    public void Inspect_ShouldReturnUnknownVariableCompilationResult_WhenExpressionDoesNotIdentifyDeclaredVariable(int statementId, string expression)
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(SimpleTarget)));
        SeedCachedInstance(projectState, new SimpleTarget());
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var result = InspectQueryExecutor.Inspect(projectState, statementId, expression, ExpressionCompiler, service);

        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.NotNull(result.CompilationResult);
        Assert.Equal(TraceValueExpressionCompilationStatus.UnknownVariable, result.CompilationResult!.Status);
        Assert.Null(result.Result);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Inspect_ShouldReturnParseErrorCompilationResult_WhenExpressionIsEmpty(string expression)
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(SimpleTarget)));
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var result = Inspect(projectState, expression, service);

        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.NotNull(result.CompilationResult);
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, result.CompilationResult!.Status);
        Assert.Null(result.Result);
    }

    [Fact]
    public void Inspect_ShouldReturnErrorChildNode_WhenPropertyGetterThrows()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(ThrowingGetterTarget)));
        SeedCachedInstance(projectState, new ThrowingGetterTarget());
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var result = Inspect(projectState, "p", service);

        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.True(result.Result.HasValue);
        Assert.Collection(result.Result.Value.Children,
            child =>
            {
                Assert.Equal("Boom", child.Name);
                Assert.Equal("System.Int32", child.TypeName);
                Assert.Equal("<get threw InvalidOperationException>", child.Summary);
                Assert.Equal(TraceValueKind.Unspecified, child.Kind);
            },
            child =>
            {
                Assert.Equal("Ok", child.Name);
                Assert.Equal("1", child.Summary);
                Assert.Equal(TraceValueKind.Primitive, child.Kind);
            });
    }

    [Fact]
    public void Inspect_ShouldReturnEvaluationThrew_WhenRootExpressionGetterThrows()
    {
        // The case where the expression being evaluated itself (a member directly under the root), not child expansion, throws a getter exception.
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(ThrowingGetterTarget)));
        SeedCachedInstance(projectState, new ThrowingGetterTarget());
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var result = Inspect(projectState, "p.Boom", service);

        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.True(result.CompilationResult!.IsAccepted);
        Assert.True(result.Result.HasValue);
        Assert.Equal(TraceValueEvaluationStatus.EvaluationThrew, result.Result.Value.EvaluationStatus);
        Assert.Contains("InvalidOperationException", result.Result.Value.Summary);
    }

    [Fact]
    public void Inspect_ShouldExcludeIndexerStaticAndWriteOnlyMembers()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(MemberFilterTarget)));
        SeedCachedInstance(projectState, new MemberFilterTarget());
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var result = Inspect(projectState, "p", service);

        // A non-public property (Hidden) is shown. It is listed after the public ones.
        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.True(result.Result.HasValue);
        Assert.Collection(result.Result.Value.Children,
            child =>
            {
                Assert.Equal("Visible", child.Name);
                Assert.Equal("5", child.Summary);
            },
            child =>
            {
                Assert.Equal("Hidden", child.Name);
                Assert.Equal("1", child.Summary);
            });
    }

    [Fact]
    public void Inspect_ShouldContinue_WhenChildToStringThrows()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(ParentWithThrowingToStringChild)));
        SeedCachedInstance(projectState, new ParentWithThrowingToStringChild());
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var result = Inspect(projectState, "p", service);

        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.True(result.Result.HasValue);
        var child = Assert.Single(result.Result.Value.Children);
        Assert.Equal("Child", child.Name);
        Assert.Equal(TraceValueKind.Object, child.Kind);
        Assert.Contains("ToString() threw", child.Summary);
    }

    [Fact]
    public void Inspect_ShouldReturnEmptyChildren_WhenTypeHasNoInspectableMembers()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(EmptyTarget)));
        SeedCachedInstance(projectState, new EmptyTarget());
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var result = Inspect(projectState, "p", service);

        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.True(result.Result.HasValue);
        Assert.Empty(result.Result.Value.Children);
    }

    /// <summary>When the member list could not be made, leaving the children empty would look like "an object without members". One child with the reason is placed, and the value of the node is kept.</summary>
    [Fact]
    public void BuildEvaluationNode_ShouldAddReasonChild_WhenMembersCannotBeListed()
    {
        // When the static type (object) and the actual type differ, the type is looked up to make the type name of the cast. It is made to fail there.
        var service = new TraceValueInspectionService(new ThrowingTypeNameResolver());

        var node = service.BuildEvaluationNode("p", TraceValueEvaluation.Ok(new SimpleTarget()), typeof(object));

        Assert.Equal(TraceValueEvaluationStatus.Ok, node.EvaluationStatus);
        Assert.Equal(TraceValueKind.Object, node.Kind);
        var reason = Assert.Single(node.Children);
        Assert.Equal("<members could not be read: InvalidOperationException>", reason.Summary);
        Assert.Equal(TraceValueEvaluationStatus.EvaluationThrew, reason.EvaluationStatus);
    }

    /// <summary>A statement whose latest value could not be kept is answered as an RTD internal error, not "not there yet" (CacheMiss). An old value is not evaluated as the latest.</summary>
    [Fact]
    [Trait("Spec", "Spec.Inspect.FailureIsNotMiss")]
    public void Inspect_ShouldReturnInternalError_WhenTheLatestSnapshotCouldNotBeKept()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(SimpleTarget)));
        SeedCachedInstance(projectState, new SimpleTarget());
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        ProjectRuntimeStateInternals.GetSnapshotCache(projectState).ReportPublishFailed(3, "OutOfMemoryException");
        var result = Inspect(projectState, "p", service);

        Assert.Equal(TraceValueInspectionStatus.Error, result.Status);
        Assert.Contains("RTD internal error", result.ErrorSummary, StringComparison.Ordinal);
        Assert.Contains("OutOfMemoryException", result.ErrorSummary, StringComparison.Ordinal);
        Assert.Null(result.Result);

        // Once the next store succeeds, it can be evaluated again.
        projectState.CaptureTraceValues(3, [new SimpleTarget()], CaptureContextToken.None);
        Assert.Equal(TraceValueInspectionStatus.Success, Inspect(projectState, "p", service).Status);
    }

    [Fact]
    public void Inspect_ShouldEvaluateMultiSegmentMemberExpression()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(NestedHolder)));
        SeedCachedInstance(projectState, new NestedHolder { Inner = new SimpleTarget() });
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var result = Inspect(projectState, "p.Inner.Count", service);

        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.True(result.CompilationResult!.IsAccepted);
        Assert.True(result.Result.HasValue);
        Assert.Equal(TraceValueKind.Primitive, result.Result.Value.Kind);
        Assert.Equal("42", result.Result.Value.Summary);
    }

    [Fact]
    public void Inspect_ShouldEvaluateIndexerExpression()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(ListHolder)));
        SeedCachedInstance(projectState, new ListHolder { Items = { 10, 20, 30 } });
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var result = Inspect(projectState, "p.Items[1]", service);

        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.True(result.Result.HasValue);
        Assert.Equal(TraceValueKind.Primitive, result.Result.Value.Kind);
        Assert.Equal("20", result.Result.Value.Summary);
    }

    [Fact]
    public void Inspect_ShouldEvaluateCompositeKeyExpression_WithNewOfTheKeyType()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(GridHolder)));
        var grid = new GridHolder();
        grid.Cells[new CellKey(1, 2)] = "occupied";
        SeedCachedInstance(projectState, grid);
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());
        const string cellKey = "RealtimeDebugger.Tests.Unit.Instrumentation.Inspect.TraceValueInspectionServiceTests.CellKey";

        var result = InspectQueryExecutor.Inspect(projectState, 3, $"p.Cells[new {cellKey}(1, 2)]", ExpressionCompiler, service);

        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.True(result.CompilationResult!.IsAccepted);
        Assert.True(result.Result.HasValue);
        Assert.Equal(TraceValueKind.String, result.Result.Value.Kind);
        Assert.Equal("occupied", result.Result.Value.Summary);
    }

    [Fact]
    public void Inspect_ShouldNotMixValues_AcrossDifferentTraceHits()
    {
        // Confirms end to end that even an expression referring to several roots (the indexer uses "second" as the index of "first")
        // does not mix values from different TraceHits, because it is evaluated against the Latest Trace Value Snapshot of the same TraceHit
        // (the counterpart of the snapshot being atomic per TraceHit).
        // If first/second were mixed across generations, the result would be 300 (old first + new second) or 222 (new first + old second), so it can be detected.
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("first", typeof(List<int>)), ("second", typeof(int)));
        projectState.ApplyTracepointSnapshot([0b1000]);
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        projectState.CaptureTraceValues(3, [new List<int> { 100, 200, 300 }, 1], CaptureContextToken.None);
        var firstResult = Inspect(projectState, "first[second]", service);
        Assert.Equal("200", firstResult.Result!.Value.Summary);

        projectState.CaptureTraceValues(3, [new List<int> { 111, 222, 333 }, 2], CaptureContextToken.None);
        var secondResult = Inspect(projectState, "first[second]", service);
        Assert.Equal("333", secondResult.Result!.Value.Summary);
    }

    [Fact]
    public void Inspect_ShouldDistinguishNullValue_FromIntermediateNull()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(NestedHolder)));
        SeedCachedInstance(projectState, new NestedHolder { Inner = null });
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var nullValueResult = Inspect(projectState, "p.Inner", service);
        Assert.Equal(TraceValueInspectionStatus.Success, nullValueResult.Status);
        Assert.Equal(TraceValueKind.Null, nullValueResult.Result!.Value.Kind);
        Assert.Equal(TraceValueEvaluationStatus.Ok, nullValueResult.Result.Value.EvaluationStatus);

        var intermediateNullResult = Inspect(projectState, "p.Inner.Count", service);
        Assert.Equal(TraceValueInspectionStatus.Success, intermediateNullResult.Status);
        Assert.Equal(TraceValueEvaluationStatus.IntermediateNull, intermediateNullResult.Result!.Value.EvaluationStatus);
    }

    [Fact]
    public void Inspect_ShouldDistinguishCompileFailure_FromCacheMiss()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(SimpleTarget)));
        var service = new TraceValueInspectionService(new ClrTypeNameResolver());

        var compileFailure = Inspect(projectState, "p.NoSuchMember", service);
        Assert.Equal(TraceValueInspectionStatus.Success, compileFailure.Status);
        Assert.False(compileFailure.CompilationResult!.IsAccepted);
        Assert.Null(compileFailure.Result);

        var cacheMiss = Inspect(projectState, "p", service);
        Assert.Equal(TraceValueInspectionStatus.CacheMiss, cacheMiss.Status);
        Assert.Null(cacheMiss.CompilationResult);
        Assert.Null(cacheMiss.Result);
    }

    [Fact]
    public void Inspect_ShouldNotRegisterAWatchExpression()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, ("p", typeof(SimpleTarget)));
        projectState.ApplyTracepointSnapshot([0b1000]);
        var inspectionService = new TraceValueInspectionService(new ClrTypeNameResolver());
        projectState.CaptureTraceValues(3, [new SimpleTarget()], CaptureContextToken.None);

        Inspect(projectState, "p.Count", inspectionService);

        var record = projectState.CaptureTraceValues(3, [new SimpleTarget()], CaptureContextToken.None);
        var variable = Assert.Single(record!.Value.Variables);
        Assert.Equal("p", variable.Name);
    }

    private static TraceValueInspectionResult Inspect(ProjectRuntimeState projectState, string expression, TraceValueInspectionService service)
        => InspectQueryExecutor.Inspect(projectState, 3, expression, ExpressionCompiler, service);

    private static void SeedCachedInstance(ProjectRuntimeState projectState, object instance)
    {
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, [instance], CaptureContextToken.None);
    }

    private static ProjectRuntimeState CreateProjectRuntimeState(int statementCount, int statementId, params (string Name, Type StaticType)[] variables)
        => ProjectRuntimeStateFactory.Create(statementCount, statementId, variables);

    private sealed class SimpleTarget
    {
        public int Count { get; set; } = 42;

        public string Message { get; set; } = "hello";

        public string? MissingText { get; set; }

        public int Threshold = 7;
    }

    private sealed class NestedHolder
    {
        public SimpleTarget? Inner { get; set; }
    }

    private sealed class ListHolder
    {
        public List<int> Items { get; set; } = new();
    }

    private readonly record struct CellKey(int Row, int Column);

    private sealed class GridHolder
    {
        public Dictionary<CellKey, string> Cells { get; } = new();
    }

    private sealed class ThrowingGetterTarget
    {
        public int Ok => 1;

        public int Boom => throw new InvalidOperationException("boom");
    }

    private sealed class MemberFilterTarget
    {
        public static int StaticCount { get; set; } = 99;

        public int Visible { get; set; } = 5;

        public int this[int index] => index;

        public int WriteOnly
        {
            set { _ = value; }
        }

        private int Hidden { get; set; } = 1;
    }

    private sealed class ParentWithThrowingToStringChild
    {
        public ThrowingToStringValue Child { get; } = new();
    }

    internal sealed class ThrowingToStringValue
    {
        public override string ToString()
        {
            throw new InvalidOperationException("Cannot format value.");
        }
    }

    private sealed class EmptyTarget
    {
    }

    private sealed class ThrowingTypeNameResolver : IClrTypeNameResolver
    {
        public Type? Resolve(string clrTypeName) => throw new InvalidOperationException("Simulated type lookup failure.");

        public Type? ResolveQualified(IReadOnlyList<string> names, IReadOnlyList<int> arities, out bool ambiguous)
            => throw new InvalidOperationException("Simulated type lookup failure.");
    }
}
