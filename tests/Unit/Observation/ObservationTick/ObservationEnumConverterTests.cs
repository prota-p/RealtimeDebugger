using RealtimeDebugger.Observation.Application.Conversion;
using RealtimeDebugger.Protocol.Messages;
using ProtocolCompilationStatus = RealtimeDebugger.Protocol.Messages.TraceValueExpressionCompilationStatus;
using ProtocolEvaluationStatus = RealtimeDebugger.Protocol.Messages.EvaluationStatus;
using ProtocolInspectStatus = RealtimeDebugger.Protocol.Messages.InspectResponseStatus;
using ProtocolVariableKind = RealtimeDebugger.Protocol.Messages.VariableKind;
using PublicCompilationStatus = RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationStatus;
using DomainEvaluationStatus = RealtimeDebugger.Observation.Domain.Models.Trace.EvaluationStatus;
using PublicInspectStatus = RealtimeDebugger.Observation.Public.Inspect.InspectResponseStatus;
using DomainVariableKind = RealtimeDebugger.Observation.Domain.Models.Trace.VariableKind;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationTick;

public sealed class ObservationEnumConverterTests
{
    [Fact]
    public void InspectResponseConverter_ShouldMapStatusesByMeaning_AndFallbackForUnknown()
    {
        var cases = new[]
        {
            (ProtocolInspectStatus.Success, PublicInspectStatus.Success),
            (ProtocolInspectStatus.ProjectRuntimeNotFound, PublicInspectStatus.ProjectRuntimeNotFound),
            (ProtocolInspectStatus.CacheMiss, PublicInspectStatus.CacheMiss),
            (ProtocolInspectStatus.Error, PublicInspectStatus.Error),
            (ProtocolInspectStatus.EvaluationTimedOut, PublicInspectStatus.EvaluationTimedOut),
            (ProtocolInspectStatus.EvaluationBusy, PublicInspectStatus.EvaluationBusy),
            ((ProtocolInspectStatus)999, PublicInspectStatus.Unspecified)
        };

        foreach (var (protocol, expected) in cases)
        {
            var converted = InspectResponseConverter.Convert(new InspectResponseMessage { Status = protocol }, Guid.Empty, Guid.Empty, projectStableKey: null);
            Assert.Equal(expected, converted.Status);
        }
    }

    [Fact]
    public void CompilationResultConverter_ShouldMapStatusesByMeaning_AndFallbackForUnknown()
    {
        var cases = new[]
        {
            (ProtocolCompilationStatus.Accepted, PublicCompilationStatus.Accepted),
            (ProtocolCompilationStatus.ParseError, PublicCompilationStatus.ParseError),
            (ProtocolCompilationStatus.UnknownVariable, PublicCompilationStatus.UnknownVariable),
            (ProtocolCompilationStatus.TypeUnresolved, PublicCompilationStatus.TypeUnresolved),
            (ProtocolCompilationStatus.Error, PublicCompilationStatus.Error),
            ((ProtocolCompilationStatus)999, PublicCompilationStatus.Unspecified)
        };

        foreach (var (protocol, expected) in cases)
        {
            var converted = TraceValueExpressionCompilationResultConverter.Convert(
                new TraceValueExpressionCompilationResult { Status = protocol });
            Assert.Equal(expected, converted.Status);
        }
    }

    [Fact]
    public void VariableNodeConverter_ShouldMapKindsAndEvaluationStatusesByMeaning_AndFallbackForUnknown()
    {
        var kindCases = new[]
        {
            (ProtocolVariableKind.Null, DomainVariableKind.Null),
            (ProtocolVariableKind.Primitive, DomainVariableKind.Primitive),
            (ProtocolVariableKind.String, DomainVariableKind.String),
            (ProtocolVariableKind.Object, DomainVariableKind.Object),
            ((ProtocolVariableKind)999, DomainVariableKind.Unspecified)
        };
        foreach (var (protocol, expected) in kindCases)
        {
            Assert.Equal(expected, VariableNodeConverter.ConvertVariableNode(new VariableNode { Kind = protocol }).Kind);
        }

        var evaluationCases = new[]
        {
            (ProtocolEvaluationStatus.Ok, DomainEvaluationStatus.Ok),
            (ProtocolEvaluationStatus.IntermediateNull, DomainEvaluationStatus.IntermediateNull),
            (ProtocolEvaluationStatus.KeyNotFound, DomainEvaluationStatus.KeyNotFound),
            (ProtocolEvaluationStatus.IndexOutOfRange, DomainEvaluationStatus.IndexOutOfRange),
            (ProtocolEvaluationStatus.EvaluationThrew, DomainEvaluationStatus.EvaluationThrew),
            ((ProtocolEvaluationStatus)999, DomainEvaluationStatus.Unspecified)
        };
        foreach (var (protocol, expected) in evaluationCases)
        {
            Assert.Equal(
                expected,
                VariableNodeConverter.ConvertVariableNode(new VariableNode { EvaluationStatus = protocol }).EvaluationStatus);
        }
    }
}
