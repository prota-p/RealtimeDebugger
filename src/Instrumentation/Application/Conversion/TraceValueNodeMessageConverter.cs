using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

/// <summary>Converts the Domain TraceValueNode to the Protocol VariableNode message. Shared by TraceHit and InspectResponse.</summary>
internal static class TraceValueNodeMessageConverter
{
    public static VariableNode ConvertVariableNode(TraceValueNode variable)
    {
        var node = new VariableNode
        {
            Name = variable.Name,
            TypeName = variable.TypeName,
            Summary = variable.Summary,
            Kind = ConvertVariableKind(variable.Kind),
            EvaluationStatus = ConvertEvaluationStatus(variable.EvaluationStatus),
            NonPublic = variable.IsNonPublic,
            ChildCastTypeName = variable.ChildCastTypeName,
            NeedsCast = variable.NeedsCast,
            NodeLimit = variable.IsNodeLimited
        };

        if (variable.OriginalLength.HasValue)
        {
            node.Length = variable.OriginalLength.Value;
        }

        var sequence = variable.Sequence;
        if (sequence != null)
        {
            node.Sequence = new SequenceState
            {
                Status = ConvertSequenceStatus(sequence.Status),
                More = sequence.More,
                Detail = sequence.Detail
            };
            if (sequence.Count.HasValue)
            {
                node.Sequence.Count = sequence.Count.Value;
            }
        }

        for (var i = 0; i < variable.Children.Count; i++)
        {
            node.Children.Add(ConvertVariableNode(variable.Children[i]));
        }

        return node;
    }

    private static SequenceStatus ConvertSequenceStatus(TraceValueSequenceStatus status)
    {
        switch (status)
        {
            case TraceValueSequenceStatus.NotTaken:
                return SequenceStatus.NotTaken;
            case TraceValueSequenceStatus.Taken:
                return SequenceStatus.Taken;
            case TraceValueSequenceStatus.Threw:
                return SequenceStatus.Threw;
            default:
                return SequenceStatus.Unspecified;
        }
    }

    private static VariableKind ConvertVariableKind(TraceValueKind kind)
    {
        switch (kind)
        {
            case TraceValueKind.Null:
                return VariableKind.Null;
            case TraceValueKind.Primitive:
                return VariableKind.Primitive;
            case TraceValueKind.String:
                return VariableKind.String;
            case TraceValueKind.Object:
                return VariableKind.Object;
            case TraceValueKind.Void:
                return VariableKind.Void;
            default:
                return VariableKind.Unspecified;
        }
    }

    private static EvaluationStatus ConvertEvaluationStatus(TraceValueEvaluationStatus status)
    {
        switch (status)
        {
            case TraceValueEvaluationStatus.Ok:
                return EvaluationStatus.Ok;
            case TraceValueEvaluationStatus.IntermediateNull:
                return EvaluationStatus.IntermediateNull;
            case TraceValueEvaluationStatus.KeyNotFound:
                return EvaluationStatus.KeyNotFound;
            case TraceValueEvaluationStatus.IndexOutOfRange:
                return EvaluationStatus.IndexOutOfRange;
            case TraceValueEvaluationStatus.EvaluationThrew:
                return EvaluationStatus.EvaluationThrew;
            case TraceValueEvaluationStatus.StepLimitReached:
                return EvaluationStatus.StepLimitReached;
            default:
                return EvaluationStatus.Unspecified;
        }
    }
}
