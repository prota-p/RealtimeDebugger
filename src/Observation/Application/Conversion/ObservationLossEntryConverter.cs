using RealtimeDebugger.Observation.Domain.Models.Trace;
using ProtocolSourceLoss = RealtimeDebugger.Protocol.Messages.SourceLoss;
using ProtocolSourceLossKind = RealtimeDebugger.Protocol.Messages.SourceLossKind;

namespace RealtimeDebugger.Observation.Application.Conversion;

internal static class ObservationLossEntryConverter
{
    public static ObservationLossEntry Convert(ProtocolSourceLoss sourceLoss)
        => ObservationLossEntry.FromSource(
            sourceLoss.BuildIdGuid,
            Convert(sourceLoss.Kind),
            sourceLoss.FromTickSeq,
            sourceLoss.ToTickSeq,
            sourceLoss.Count,
            sourceLoss.HasFirstSeq ? sourceLoss.FirstSeq : null);

    public static ObservationLossKind Convert(ProtocolSourceLossKind kind)
        => kind switch
        {
            ProtocolSourceLossKind.TraceEvent => ObservationLossKind.TraceEvent,
            ProtocolSourceLossKind.Internal => ObservationLossKind.Internal,
            // Even for an unknown kind, "N items were discarded in this window" can be written as a fact. Drop only the kind label.
            _ => ObservationLossKind.Unspecified,
        };
}
