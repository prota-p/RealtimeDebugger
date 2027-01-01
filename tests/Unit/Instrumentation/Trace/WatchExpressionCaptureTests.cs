using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Application.Control;
using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace;

public sealed class WatchExpressionCaptureTests
{
    private static readonly TraceValueInspectionService InspectionService = new(new ClrTypeNameResolver());

    private static readonly TraceValueExpressionCompiler ExpressionCompiler =
        DebuggeeRuntimeGraphFactory.CreateExpressionCompiler();

    private static void ApplyWatch(ProjectRuntimeState projectState, params (int StatementId, string Expression)[] entries)
    {
        projectState.ApplyWatchExpressionSnapshot(
            entries.Select(entry => new WatchExpressionRequest(entry.StatementId, entry.Expression)).ToArray(),
            ExpressionCompiler,
            InspectionService);
    }

    [Fact]
    [Trait("Spec", "Spec.WatchExpression.LocalIsNotCapturedTwice")]
    public void CaptureTraceValues_ShouldPointAtTheLocal_WhenWatchExpressionIsALocalItself()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("other", typeof(int)), ("payload", typeof(CountingValue))]);
        projectState.ApplyTracepointSnapshot([0b1000]);
        ApplyWatch(projectState, (3, "payload"), (3, "payload.Inner"));
        var payload = new CountingValue();

        var record = projectState.CaptureTraceValues(3, [7, payload], CaptureContextToken.None);

        Assert.NotNull(record);
        Assert.Equal(4, record.Value.Variables.Count);
        // The boundary between the origins: the first 2 are Locals, and the rest are the evaluation results of expressions.
        Assert.Equal(2, record.Value.LocalCount);

        // The expression payload is not taken again; the value taken at index 1 of Locals is used. The user's ToString runs only once per hit.
        Assert.Equal(("payload", "counting"), (record.Value.Variables[2].Name, record.Value.Variables[2].Summary));
        Assert.Same(record.Value.Variables[1].Summary, record.Value.Variables[2].Summary);
        Assert.Equal([1, CompiledTraceValueExpression.NotALocal], record.Value.WatchLocalIndexes);
        Assert.Equal(1, payload.ToStringCalls);

        // An expression that is not a variable itself is evaluated from the root.
        Assert.Equal("payload.Inner", record.Value.Variables[3].Name);
        Assert.Equal(1, payload.InnerGetterCalls);
    }

    [Fact]
    [Trait("Spec", "Spec.Trace.LocalsCanBeLeftOut")]
    public void CaptureTraceValues_ShouldNotSummarizeLocals_AndEvaluateTheLocalItself_WhenLocalsAreNotRecorded()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("other", typeof(CountingValue)), ("payload", typeof(CountingValue))]);
        projectState.ApplyTracepointSnapshot([0b1000], localsNotRecordedBits: [0b1000]);
        ApplyWatch(projectState, (3, "payload"));
        var other = new CountingValue();
        var payload = new CountingValue();

        var record = projectState.CaptureTraceValues(3, [other, payload], CaptureContextToken.None);

        Assert.NotNull(record);
        Assert.True(record.Value.LocalsNotRecorded);
        Assert.Equal(0, record.Value.LocalCount);
        Assert.Null(record.Value.WatchLocalIndexes);

        // Variables not being watched are not summarized (ToString is not called). An expression that is a variable itself has no Locals to point at, so it summarizes by itself
        var evaluated = Assert.Single(record.Value.Variables);
        Assert.Equal(("payload", "counting"), (evaluated.Name, evaluated.Summary));
        Assert.Equal(0, other.ToStringCalls);
        Assert.Equal(1, payload.ToStringCalls);
    }

    [Fact]
    [Trait("Spec", "Spec.Trace.LocalsCanBeLeftOut")]
    public void CaptureTraceValues_ShouldKeepTheValuesForInspect_WhenLocalsAreNotRecorded()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("payload", typeof(PayloadValue))]);
        projectState.ApplyTracepointSnapshot([0b1000], localsNotRecordedBits: [0b1000]);

        var record = projectState.CaptureTraceValues(3, [new PayloadValue()], CaptureContextToken.None);

        Assert.NotNull(record);
        Assert.Empty(record.Value.Variables);
        // The value array is remembered, so the variables of the latest hit can be read with Inspect
        var inspected = InspectQueryExecutor.Inspect(projectState, 3, "payload", ExpressionCompiler, InspectionService);
        Assert.Equal(TraceValueInspectionStatus.Success, inspected.Status);
    }

    [Fact]
    public void CaptureTraceValues_ShouldRecordLocalsAgain_WhenTheSettingIsTurnedBack()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("payload", typeof(PayloadValue))]);
        projectState.ApplyTracepointSnapshot([0b1000], localsNotRecordedBits: [0b1000]);
        projectState.ApplyTracepointSnapshot([0b1000]);

        var record = projectState.CaptureTraceValues(3, [new PayloadValue()], CaptureContextToken.None);

        Assert.NotNull(record);
        Assert.False(record.Value.LocalsNotRecorded);
        Assert.Equal(1, record.Value.LocalCount);
    }

    [Fact]
    [Trait("Spec", "Spec.WatchExpression.SummaryOnly")]
    public void CaptureTraceValues_ShouldNotReadMembers_WhenWatchedValueIsAnObject()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("payload", typeof(CountingValue))]);
        projectState.ApplyTracepointSnapshot([0b1000]);
        ApplyWatch(projectState, (3, "payload.Inner"));
        var payload = new CountingValue();

        var record = projectState.CaptureTraceValues(3, [payload], CaptureContextToken.None);

        Assert.NotNull(record);
        var evaluated = record.Value.Variables[1];
        Assert.Equal(TraceValueKind.Object, evaluated.Kind);
        Assert.Equal(TraceValueEvaluationStatus.Ok, evaluated.EvaluationStatus);

        // The result of an expression is only a summary. The members (getters) of the resulting Object are not read.
        Assert.Empty(evaluated.Children);
        Assert.Equal(0, payload.Inner.GetterCalls);
        Assert.Null(record.Value.WatchLocalIndexes);
    }

    [Fact]
    public void CaptureTraceValues_ShouldRemainDepthZero_WhenWatchExpressionIsNotConfigured()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("payload", typeof(PayloadValue))]);
        projectState.ApplyTracepointSnapshot([0b1000]);

        var record = projectState.CaptureTraceValues(3, [new PayloadValue()], CaptureContextToken.None);

        Assert.NotNull(record);
        var payload = Assert.Single(record.Value.Variables);
        Assert.Equal(1, record.Value.LocalCount);
        Assert.Equal(TraceValueKind.Object, payload.Kind);
        Assert.Empty(payload.Children);
    }

    [Fact]
    public void CaptureTraceValues_ShouldStopEvaluating_WhenEmptyWatchExpressionSnapshotIsApplied()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("payload", typeof(PayloadValue))]);
        projectState.ApplyTracepointSnapshot([0b1000]);
        ApplyWatch(projectState, (3, "payload.Message"));

        var watchedRecord = projectState.CaptureTraceValues(3, [new PayloadValue()], CaptureContextToken.None);

        ApplyWatch(projectState);
        var clearedRecord = projectState.CaptureTraceValues(3, [new PayloadValue()], CaptureContextToken.None);

        Assert.NotNull(watchedRecord);
        Assert.NotNull(clearedRecord);
        Assert.Equal(2, watchedRecord.Value.Variables.Count);
        Assert.Equal("payload", Assert.Single(clearedRecord.Value.Variables).Name);
    }

    [Fact]
    public void CaptureTraceValues_ShouldNotExpand_WhenWatchedValueIsNotObjectKind()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("text", typeof(string)), ("count", typeof(int)), ("missing", typeof(string))]);
        projectState.ApplyTracepointSnapshot([0b1000]);
        ApplyWatch(projectState, (3, "text"), (3, "count"), (3, "missing"));

        var record = projectState.CaptureTraceValues(3, ["hello", 42, null], CaptureContextToken.None);

        Assert.NotNull(record);
        Assert.Equal(6, record.Value.Variables.Count);
        Assert.All(record.Value.Variables, variable => Assert.Empty(variable.Children));
        Assert.Equal(TraceValueKind.String, record.Value.Variables[3].Kind);
        Assert.Equal(TraceValueKind.Primitive, record.Value.Variables[4].Kind);
        Assert.Equal(TraceValueKind.Null, record.Value.Variables[5].Kind);
        Assert.Equal(TraceValueEvaluationStatus.Ok, record.Value.Variables[5].EvaluationStatus);
    }

    [Fact]
    public void CaptureTraceValues_ShouldIgnoreWatchExpression_ForUndeclaredVariableAndOutOfRangeStatement()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("payload", typeof(PayloadValue))]);
        projectState.ApplyTracepointSnapshot([0b1000]);
        ApplyWatch(projectState, (3, "unknownVariable"), (-1, "payload"), (999, "payload"));

        var record = projectState.CaptureTraceValues(3, [new PayloadValue()], CaptureContextToken.None);

        Assert.NotNull(record);
        Assert.Empty(Assert.Single(record.Value.Variables).Children);
    }

    [Fact]
    public void CaptureTraceValues_ShouldEvaluateMultiSegmentExpression()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("payload", typeof(PayloadValue))]);
        projectState.ApplyTracepointSnapshot([0b1000]);
        ApplyWatch(projectState, (3, "payload.Message"));

        var record = projectState.CaptureTraceValues(3, [new PayloadValue()], CaptureContextToken.None);

        Assert.NotNull(record);
        var evaluated = record.Value.Variables[1];
        Assert.Equal("payload.Message", evaluated.Name);
        Assert.Equal("hello", evaluated.Summary);
        Assert.Equal(TraceValueKind.String, evaluated.Kind);
        Assert.Equal(TraceValueEvaluationStatus.Ok, evaluated.EvaluationStatus);
    }

    [Fact]
    public void CaptureTraceValues_ShouldDistinguishNullValue_FromIntermediateNull()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("holder", typeof(HolderValue))]);
        projectState.ApplyTracepointSnapshot([0b1000]);
        ApplyWatch(projectState, (3, "holder.Inner"), (3, "holder.Inner.Message"));

        var record = projectState.CaptureTraceValues(3, [new HolderValue { Inner = null }], CaptureContextToken.None);

        Assert.NotNull(record);
        Assert.Equal(3, record.Value.Variables.Count);

        var nullValue = record.Value.Variables[1];
        Assert.Equal("holder.Inner", nullValue.Name);
        Assert.Equal(TraceValueKind.Null, nullValue.Kind);
        Assert.Equal(TraceValueEvaluationStatus.Ok, nullValue.EvaluationStatus);
        Assert.Equal("null", nullValue.Summary);

        var unevaluable = record.Value.Variables[2];
        Assert.Equal("holder.Inner.Message", unevaluable.Name);
        Assert.Equal(TraceValueEvaluationStatus.IntermediateNull, unevaluable.EvaluationStatus);
        Assert.Contains("intermediate null", unevaluable.Summary);
        Assert.Empty(unevaluable.Children);
    }

    [Fact]
    public void CaptureTraceValues_ShouldContinue_WhenExpressionEvaluationThrows()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("payload", typeof(ThrowingGetterValue))]);
        projectState.ApplyTracepointSnapshot([0b1000]);
        ApplyWatch(projectState, (3, "payload.Boom"), (3, "payload.Ok"));

        var record = projectState.CaptureTraceValues(3, [new ThrowingGetterValue()], CaptureContextToken.None);

        Assert.NotNull(record);
        Assert.Equal(3, record.Value.Variables.Count);

        var threw = record.Value.Variables[1];
        Assert.Equal("payload.Boom", threw.Name);
        Assert.Equal(TraceValueEvaluationStatus.EvaluationThrew, threw.EvaluationStatus);
        Assert.Contains("InvalidOperationException", threw.Summary);

        var ok = record.Value.Variables[2];
        Assert.Equal("payload.Ok", ok.Name);
        Assert.Equal("1", ok.Summary);
        Assert.Equal(TraceValueEvaluationStatus.Ok, ok.EvaluationStatus);
    }

    [Fact]
    public void ConvertVariableNode_ShouldMapEvaluationStatus()
    {
        var node = new TraceValueNode("holder.Inner.Message", string.Empty, "<intermediate null>", TraceValueKind.Unspecified, [], TraceValueEvaluationStatus.IntermediateNull);

        var message = TraceValueNodeMessageConverter.ConvertVariableNode(node);

        Assert.Equal(EvaluationStatus.IntermediateNull, message.EvaluationStatus);
    }

    [Fact]
    public void ConvertVariableNode_ShouldMapChildrenRecursively()
    {
        var child = new TraceValueNode("Count", "System.Int32", "42", TraceValueKind.Primitive);
        var root = new TraceValueNode("payload", "Payload", "Payload", TraceValueKind.Object).WithChildren([child]);

        var rootNode = TraceValueNodeMessageConverter.ConvertVariableNode(root);

        Assert.Equal("payload", rootNode.Name);
        var childNode = Assert.Single(rootNode.Children);
        Assert.Equal("Count", childNode.Name);
        Assert.Equal("42", childNode.Summary);
        Assert.Equal(VariableKind.Primitive, childNode.Kind);
        Assert.Empty(childNode.Children);
    }

    [Fact]
    public async Task HandleAsync_ShouldApplyWatchExpressionSnapshot_AndIgnoreUnsupportedPaths()
    {
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("payload", typeof(PayloadValue))]));
        var handler = CreateControlMessageHandler(projectRepository);

        // One configuration message replaces everything, so the Tracepoint is also carried in the same message.
        var snapshot = new ProjectObservationConfigurationSnapshot
        {
            BuildIdGuid = projectState.BuildId
        };
        snapshot.EnabledTracepointBits.Add(0b1000);
        snapshot.WatchExpressions.Add(new WatchExpressionEntry { StatementId = 3, Expression = "payload" });
        snapshot.WatchExpressions.Add(new WatchExpressionEntry { StatementId = 3, Expression = "payload.ref" });
        snapshot.WatchExpressions.Add(new WatchExpressionEntry { StatementId = 3, Expression = "" });
        var message = new ObservationConfigurationMessage();
        message.ProjectSnapshots.Add(snapshot);

        await handler.HandleAsync(message);

        var record = projectState.CaptureTraceValues(3, [new PayloadValue()], CaptureContextToken.None);
        Assert.Equal(2, record!.Value.Variables.Count);
        var evaluated = record.Value.Variables[1];
        Assert.Equal("payload", evaluated.Name);
        Assert.Equal([0], record.Value.WatchLocalIndexes);
    }

    /// <summary>Preparing expressions (compile) does not change what is in effect. They take effect only at the swap (one configuration message switches over after the preparation of all projects is done).</summary>
    [Fact]
    public void PrepareWatchExpressionSnapshot_ShouldNotTakeEffect_UntilCommitted()
    {
        var projectState = CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("payload", typeof(PayloadValue))]);
        projectState.ApplyTracepointSnapshot([0b1000]);

        var prepared = projectState.PrepareWatchExpressionSnapshot([new WatchExpressionRequest(3, "payload.Count")], ExpressionCompiler, InspectionService);

        Assert.True(Assert.Single(prepared.Results).IsAccepted);
        Assert.Equal(1, projectState.CaptureTraceValues(3, [new PayloadValue()], CaptureContextToken.None)!.Value.Variables.Count);

        projectState.CommitWatchExpressionSnapshot(prepared);

        var record = projectState.CaptureTraceValues(3, [new PayloadValue()], CaptureContextToken.None);
        Assert.Equal(["payload", "payload.Count"], record!.Value.Variables.Select(variable => variable.Name));
    }

    /// <summary>One configuration message is a replacement of everything. A kind it does not carry is removed (a message without Tracepoints clears the previous Tracepoints).</summary>
    [Fact]
    public async Task HandleAsync_ShouldReplaceEveryKind_WithOneMessage()
    {
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(CreateProjectRuntimeState(statementCount: 8, statementId: 3, [("payload", typeof(PayloadValue))]));
        var handler = CreateControlMessageHandler(projectRepository);
        var first = new ProjectObservationConfigurationSnapshot { BuildIdGuid = projectState.BuildId };
        first.EnabledTracepointBits.Add(0b1000);
        first.WatchExpressions.Add(new WatchExpressionEntry { StatementId = 3, Expression = "payload.Count" });
        first.WaitPoints.Add(new WaitPointEntry { StatementId = 3, WaitMs = 250 });
        var firstMessage = new ObservationConfigurationMessage { Revision = 1 };
        firstMessage.ProjectSnapshots.Add(first);

        await handler.HandleAsync(firstMessage);

        Assert.Equal(2, projectState.CaptureTraceValues(3, [new PayloadValue()], CaptureContextToken.None)!.Value.Variables.Count);
        Assert.Equal(250, projectState.GetWaitPointMilliseconds(3));

        var secondMessage = new ObservationConfigurationMessage { Revision = 2 };
        secondMessage.ProjectSnapshots.Add(new ProjectObservationConfigurationSnapshot { BuildIdGuid = projectState.BuildId });

        await handler.HandleAsync(secondMessage);

        Assert.False(projectState.RecordStatementExecution(3));
        Assert.Equal(0, projectState.GetWaitPointMilliseconds(3));
    }

    [Fact]
    public async Task HandleAsync_ShouldNotThrow_WhenProjectIsUnknown()
    {
        var handler = CreateControlMessageHandler(new ProjectRuntimeRepository());
        var snapshot = new ProjectObservationConfigurationSnapshot
        {
            BuildIdGuid = Guid.NewGuid()
        };
        snapshot.WatchExpressions.Add(new WatchExpressionEntry { StatementId = 3, Expression = "payload" });
        var message = new ObservationConfigurationMessage();
        message.ProjectSnapshots.Add(snapshot);

        await handler.HandleAsync(message);
    }

    private static DebuggeeControlMessageHandler CreateControlMessageHandler(ProjectRuntimeRepository projectRepository)
        => DebuggeeRuntimeGraphFactory.CreateControlMessageHandler(projectRepository, ExpressionCompiler);

    private static ProjectRuntimeState CreateProjectRuntimeState(int statementCount, int statementId, (string Name, Type StaticType)[] variables)
        => ProjectRuntimeStateFactory.Create(statementCount, statementId, variables);

    private sealed class PayloadValue
    {
        public int Count { get; set; } = 42;

        public string Message { get; set; } = "hello";

        public string? Note { get; set; }
    }

    /// <summary>A value that counts how many times user code (ToString and getters) ran.</summary>
    private sealed class CountingValue
    {
        private readonly CountingInner _inner = new();

        public int ToStringCalls { get; private set; }

        public int InnerGetterCalls { get; private set; }

        public CountingInner Inner
        {
            get
            {
                InnerGetterCalls++;
                return _inner;
            }
        }

        public override string ToString()
        {
            ToStringCalls++;
            return "counting";
        }
    }

    private sealed class CountingInner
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

    private sealed class HolderValue
    {
        public PayloadValue? Inner { get; set; }
    }

    private sealed class ThrowingGetterValue
    {
        public int Ok => 1;

        public int Boom => throw new InvalidOperationException("boom");
    }
}
