using ProtocolEvaluationStatus = RealtimeDebugger.Protocol.Messages.EvaluationStatus;
using ProtocolVariableKind = RealtimeDebugger.Protocol.Messages.VariableKind;
using ProtocolVariableNode = RealtimeDebugger.Protocol.Messages.VariableNode;
using DomainEvaluationStatus = RealtimeDebugger.Observation.Domain.Models.Trace.EvaluationStatus;
using DomainVariableKind = RealtimeDebugger.Observation.Domain.Models.Trace.VariableKind;
using DomainVariableNode = RealtimeDebugger.Observation.Domain.Models.Trace.VariableNode;
using ProtocolSequenceState = RealtimeDebugger.Protocol.Messages.SequenceState;
using ProtocolSequenceStatus = RealtimeDebugger.Protocol.Messages.SequenceStatus;
using DomainSequenceState = RealtimeDebugger.Observation.Domain.Models.Trace.SequenceState;
using DomainSequenceStatus = RealtimeDebugger.Observation.Domain.Models.Trace.SequenceStatus;

namespace RealtimeDebugger.Observation.Application.Conversion;

/// <summary>Converts the Protocol VariableNode message to the Domain VariableNode. Shared by TraceHit and InspectResponse.</summary>
internal static class VariableNodeConverter
{
    public static DomainVariableNode ConvertVariableNode(ProtocolVariableNode variable)
    {
        return new DomainVariableNode(
            variable.Name,
            variable.TypeName,
            variable.Summary,
            ConvertVariableKind(variable.Kind),
            ConvertVariableNodes(variable.Children),
            ConvertEvaluationStatus(variable.EvaluationStatus),
            variable.NonPublic,
            variable.ChildCastTypeName,
            variable.NeedsCast,
            variable.Sequence == null ? null : ConvertSequence(variable.Sequence),
            variable.HasLength ? variable.Length : null,
            variable.NodeLimit);
    }

    private static DomainSequenceState ConvertSequence(ProtocolSequenceState sequence)
        => new(
            sequence.Status switch
            {
                ProtocolSequenceStatus.NotTaken => DomainSequenceStatus.NotTaken,
                ProtocolSequenceStatus.Taken => DomainSequenceStatus.Taken,
                ProtocolSequenceStatus.Threw => DomainSequenceStatus.Threw,
                _ => DomainSequenceStatus.Unspecified
            },
            sequence.HasCount ? sequence.Count : null,
            sequence.More,
            sequence.Detail);

    public static IReadOnlyList<DomainVariableNode> ConvertVariableNodes(IReadOnlyList<ProtocolVariableNode> variables)
    {
        if (variables.Count == 0)
        {
            return [];
        }

        var converted = new DomainVariableNode[variables.Count];
        for (var i = 0; i < variables.Count; i++)
        {
            converted[i] = ConvertVariableNode(variables[i]);
        }

        return converted;
    }

    private static DomainVariableKind ConvertVariableKind(ProtocolVariableKind kind)
    {
        return kind switch
        {
            ProtocolVariableKind.Unspecified => DomainVariableKind.Unspecified,
            ProtocolVariableKind.Null => DomainVariableKind.Null,
            ProtocolVariableKind.Primitive => DomainVariableKind.Primitive,
            ProtocolVariableKind.String => DomainVariableKind.String,
            ProtocolVariableKind.Object => DomainVariableKind.Object,
            ProtocolVariableKind.Void => DomainVariableKind.Void,
            _ => DomainVariableKind.Unspecified
        };
    }

    private static DomainEvaluationStatus ConvertEvaluationStatus(ProtocolEvaluationStatus status)
    {
        return status switch
        {
            ProtocolEvaluationStatus.Unspecified => DomainEvaluationStatus.Unspecified,
            ProtocolEvaluationStatus.Ok => DomainEvaluationStatus.Ok,
            ProtocolEvaluationStatus.IntermediateNull => DomainEvaluationStatus.IntermediateNull,
            ProtocolEvaluationStatus.KeyNotFound => DomainEvaluationStatus.KeyNotFound,
            ProtocolEvaluationStatus.IndexOutOfRange => DomainEvaluationStatus.IndexOutOfRange,
            ProtocolEvaluationStatus.EvaluationThrew => DomainEvaluationStatus.EvaluationThrew,
            ProtocolEvaluationStatus.StepLimitReached => DomainEvaluationStatus.StepLimitReached,
            _ => DomainEvaluationStatus.Unspecified
        };
    }
}
