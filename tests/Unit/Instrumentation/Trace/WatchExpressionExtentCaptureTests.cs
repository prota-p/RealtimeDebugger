using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace;

/// <summary>A Watch Expression with an extent (Trace Value Extent) written copies the value at every hit with the same behavior as Inspect.</summary>
public sealed class WatchExpressionExtentCaptureTests
{
    private static readonly TraceValueInspectionService InspectionService = new(new ClrTypeNameResolver());

    private static readonly TraceValueExpressionCompiler ExpressionCompiler =
        DebuggeeRuntimeGraphFactory.CreateExpressionCompiler();

    [Fact]
    [Trait("Spec", "Spec.WatchExpression.ExtentIsCopiedPerHit")]
    public void Capture_ShouldCopyElementsAndMembers_AsTheExtentSays()
    {
        var projectState = Watching(typeof(Order), new WatchExpressionRequest(3, "order.Lines", TraceValueExtent.ForWatch(depth: 1, elements: 2, chars: null)));
        var order = new Order { Lines = { new Line("A", 1), new Line("B", 2), new Line("C", 3) } };

        var watched = Capture(projectState, order)[1];

        Assert.Equal("order.Lines", watched.Name);
        Assert.Equal((TraceValueSequenceStatus.Taken, 3L, true), (watched.Sequence!.Status, watched.Sequence.Count, watched.Sequence.More));
        Assert.Equal(["[0]", "[1]"], watched.Children.Select(child => child.Name));
        Assert.Equal([("Quantity", "1"), ("Sku", "A")], watched.Children[0].Children.Select(member => (member.Name, member.Summary)));
    }

    /// <summary>The extent is applied to the current value at each hit (the tree of the previous hit is not reused).</summary>
    [Fact]
    public void Capture_ShouldCopyTheCurrentValue_OnEveryHit()
    {
        var projectState = Watching(typeof(Order), new WatchExpressionRequest(3, "order.Lines", TraceValueExtent.ForWatch(depth: 0, elements: 10, chars: null)));
        var order = new Order { Lines = { new Line("A", 1) } };

        var first = Capture(projectState, order)[1];
        order.Lines.Add(new Line("B", 2));
        var second = Capture(projectState, order)[1];

        Assert.Equal((1, 2), (first.Children.Count, second.Children.Count));
    }

    [Fact]
    [Trait("Spec", "Spec.WatchExpression.SummaryOnly")]
    public void Capture_ShouldNotEnumerateOrReadMembers_WhenTheExtentIsOmitted()
    {
        var projectState = Watching(typeof(Order), new WatchExpressionRequest(3, "order.Lazy"), new WatchExpressionRequest(3, "order.Counting"));
        var order = new Order();

        var variables = Capture(projectState, order);

        Assert.All(variables, variable => Assert.Empty(variable.Children));
        Assert.Equal((0, 0), (order.LazyEnumerations, order.Counting.GetterCalls));
    }

    /// <summary>A sequence without a count (an iterator) is enumerated at every hit only when elements is written.</summary>
    [Fact]
    public void Capture_ShouldEnumerateALazySequenceOncePerHit_OnlyWhenElementsIsWritten()
    {
        var depthOnly = Watching(typeof(Order), new WatchExpressionRequest(3, "order.Lazy", TraceValueExtent.ForWatch(depth: 1, elements: null, chars: null)));
        var withElements = Watching(typeof(Order), new WatchExpressionRequest(3, "order.Lazy", TraceValueExtent.ForWatch(depth: 0, elements: 2, chars: null)));
        var order = new Order();

        Capture(depthOnly, order);
        Assert.Equal(0, order.LazyEnumerations);

        var watched = Capture(withElements, order)[1];
        Capture(withElements, order);

        Assert.Equal(["1", "2"], watched.Children.Select(child => child.Summary));
        Assert.True(watched.Sequence!.More);
        Assert.Equal(2, order.LazyEnumerations);
    }

    /// <summary>An exception in the middle of the enumeration keeps what was copied and is said in the status. The hit and the other expressions remain.</summary>
    [Fact]
    public void Capture_ShouldKeepTheHitAndTheElementsTakenSoFar_WhenEnumerationThrows()
    {
        var projectState = Watching(
            typeof(Order),
            new WatchExpressionRequest(3, "order.Failing", TraceValueExtent.ForWatch(depth: 0, elements: 10, chars: null)),
            new WatchExpressionRequest(3, "order.Id"));

        var variables = Capture(projectState, new Order());

        Assert.Equal(["order", "order.Failing", "order.Id"], variables.Select(variable => variable.Name));
        Assert.Equal(TraceValueSequenceStatus.Threw, variables[1].Sequence!.Status);
        Assert.Contains("InvalidOperationException after 1 elements", variables[1].Sequence!.Detail, StringComparison.Ordinal);
        Assert.Single(variables[1].Children);
        Assert.Equal("7", variables[2].Summary);
    }

    /// <summary>An exception of a member's getter is written in that node (the same text even after repeated hits switch to the compiled reader).</summary>
    [Fact]
    public void Capture_ShouldReportAThrowingMemberTheSameWay_BeforeAndAfterTheReaderIsCompiled()
    {
        var projectState = Watching(typeof(Order), new WatchExpressionRequest(3, "order.Broken", TraceValueExtent.ForWatch(depth: 1, elements: null, chars: null)));
        var order = new Order();

        var summaries = Enumerable.Range(0, InspectableMember.ReadsBeforeCompiling * 2)
            .Select(_ => Capture(projectState, order)[1].Children.Select(member => (member.Name, member.Summary)).ToArray())
            .ToArray();

        Assert.Equal([("Boom", "<get threw InvalidOperationException>"), ("Ok", "1")], summaries[0]);
        Assert.All(summaries, summary => Assert.Equal(summaries[0], summary));
    }

    /// <summary>The limit on the number of nodes (per value) is the same as for Inspect. What exceeds it is cut and marked.</summary>
    [Fact]
    public void Capture_ShouldStopAtTheNodeLimit()
    {
        var projectState = Watching(typeof(Order), new WatchExpressionRequest(3, "order.Lines", TraceValueExtent.ForWatch(depth: 1, elements: 1_000, chars: null)));
        var order = new Order();
        order.Lines.AddRange(Enumerable.Range(0, 1_000).Select(i => new Line("S" + i, i)));

        var watched = Capture(projectState, order)[1];

        Assert.True(CountNodes(watched) <= TraceValueExtent.MaxNodes);
        Assert.Contains(watched.Children, child => child.IsNodeLimited);
    }

    /// <summary>An expression with an extent written copies its own tree even when it is a variable of Locals itself (the node of Locals stays a summary only; ToString runs twice).</summary>
    [Fact]
    [Trait("Spec", "Spec.WatchExpression.LocalIsNotCapturedTwice")]
    public void Capture_ShouldCopyItsOwnTree_WhenAWatchExpressionWithAnExtentIsALocalItself()
    {
        var projectState = Watching(typeof(Order), new WatchExpressionRequest(3, "order", TraceValueExtent.ForWatch(depth: 1, elements: null, chars: null)));
        var order = new Order();

        var record = projectState.CaptureTraceValues(3, [order], CaptureContextToken.None)!.Value;

        Assert.Null(record.WatchLocalIndexes);
        Assert.Empty(record.Variables[0].Children);
        Assert.Contains(record.Variables[1].Children, member => member.Name == "Id");
        Assert.Equal(2, order.ToStringCalls);
    }

    /// <summary>An expression with only chars written copies long text without cutting it, and adds no children.</summary>
    [Fact]
    public void Capture_ShouldKeepALongString_WhenOnlyCharsIsWritten()
    {
        var projectState = Watching(typeof(Order), new WatchExpressionRequest(3, "order.Note"), new WatchExpressionRequest(3, "order.Note + \"\"", TraceValueExtent.ForWatch(null, null, chars: 1_000)));
        var order = new Order { Note = new string('x', 600) };

        var variables = Capture(projectState, order);

        Assert.True(variables[1].Summary.Length < 300, variables[1].Summary);
        Assert.Equal(order.Note, variables[2].Summary);
        Assert.Empty(variables[2].Children);
    }

    /// <summary>The step limit is baked in per expression (the same expression with a different limit is a different evaluator).</summary>
    [Fact]
    public void Capture_ShouldStopTheExpression_AtItsOwnStepLimit()
    {
        const string Expression = "order.Lines.Where(line => line.Quantity > 0).Count()";
        var tight = Watching(typeof(Order), new WatchExpressionRequest(3, Expression, steps: 5));
        var loose = Watching(typeof(Order), new WatchExpressionRequest(3, Expression));
        var order = new Order();
        order.Lines.AddRange(Enumerable.Range(1, 100).Select(i => new Line("S", i)));

        Assert.Equal(TraceValueEvaluationStatus.StepLimitReached, Capture(tight, order)[1].EvaluationStatus);
        Assert.Equal("100", Capture(loose, order)[1].Summary);
    }

    private static ProjectRuntimeState Watching(Type localType, params WatchExpressionRequest[] entries)
    {
        var projectState = ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, [("order", localType)]);
        projectState.ApplyTracepointSnapshot([0b1000]);
        Assert.All(projectState.ApplyWatchExpressionSnapshot(entries, ExpressionCompiler, InspectionService), result => Assert.True(result.IsAccepted, result.ErrorSummary));
        return projectState;
    }

    private static IReadOnlyList<TraceValueNode> Capture(ProjectRuntimeState projectState, object local)
        => projectState.CaptureTraceValues(3, [local], CaptureContextToken.None)!.Value.Variables;

    private static int CountNodes(TraceValueNode node) => 1 + node.Children.Sum(CountNodes);

    public sealed class Line(string sku, int quantity)
    {
        public string Sku { get; } = sku;

        public int Quantity { get; } = quantity;
    }

    public sealed class Order
    {
        public int Id => 7;

        public string Note { get; set; } = string.Empty;

        public List<Line> Lines { get; } = [];

        public int LazyEnumerations { get; private set; }

        public int ToStringCalls { get; private set; }

        public CountingMember Counting { get; } = new();

        public ThrowingMember Broken { get; } = new();

        public IEnumerable<int> Lazy
        {
            get
            {
                return Iterate();

                IEnumerable<int> Iterate()
                {
                    LazyEnumerations++;
                    yield return 1;
                    yield return 2;
                    yield return 3;
                }
            }
        }

        public IEnumerable<int> Failing
        {
            get
            {
                return Iterate();

                static IEnumerable<int> Iterate()
                {
                    yield return 1;
                    throw new InvalidOperationException("boom");
                }
            }
        }

        public override string ToString()
        {
            ToStringCalls++;
            return "order";
        }
    }

    public sealed class CountingMember
    {
        private int _getterCalls;

        public int GetterCalls => _getterCalls;

        public int Value
        {
            get
            {
                _getterCalls++;
                return 1;
            }
        }
    }

    public sealed class ThrowingMember
    {
        public int Ok => 1;

        public int Boom => throw new InvalidOperationException("boom");
    }
}
