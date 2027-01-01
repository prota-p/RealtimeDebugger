using System.Reflection;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.NetArch;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;
using RealtimeDebugger.Tests.Architecture.Policies;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.TypeNamespaces;
using static RealtimeDebugger.Tests.Architecture.Support.ArchitectureTestHelpers;

namespace RealtimeDebugger.Tests.Architecture.Protocol;

public class ProtocolArchitectureTests
{
    private static readonly Assembly ProtocolAssembly =
        typeof(ProjectInstrumentationMap).Assembly;

    private static readonly Assembly InstrumentationAssembly =
        typeof(RealtimeDebugger.Instrumentation.Application.DebuggeeRuntimeOrchestrator).Assembly;

    private static readonly Assembly ObservationAssembly =
        typeof(RealtimeDebugger.Observation.Application.DebuggerRuntimeOrchestrator).Assembly;

    /// <summary>Namespace of the wire contract (`Messages/` + `Messages/Encoding/`).</summary>
    private static readonly string MessagesNamespace =
        GetNamespacePrefix(typeof(IProtocolMessage));

    /// <summary>Namespace of the file contract (`InstrumentationMap/`).</summary>
    private static readonly string InstrumentationMapNamespace =
        GetNamespacePrefix(typeof(ProjectInstrumentationMap));

    /// <summary>Namespace of the transport of the wire contract (`Transport/`).</summary>
    private static readonly string TransportNamespace =
        GetNamespacePrefix(typeof(WebSocketMessageBroker));

    [Theory]
    [MemberData(nameof(ContractNamespaces))]
    public void Contracts_ShouldNotHaveDependencyOn_Transport(string contractNamespace)
    {
        AssertNamespaceShouldNotDependOn(
            ProtocolAssembly,
            contractNamespace,
            TransportNamespace,
            ArchitecturePolicies.Protocol.ContractsNoTransport);
    }

    public static TheoryData<string> ContractNamespaces() => new(MessagesNamespace, InstrumentationMapNamespace);

    [Fact]
    public void TwoContracts_ShouldNotDependOnEachOther()
    {
        // The wire contract (Instrumentation ↔ Observation) and the file contract (Transformation → Instrumentation / Observation) are
        // independent contracts whose parties and means of transmission differ. The structure guarantees that a change of one does not spread to the other.
        AssertNamespaceShouldNotDependOn(
            ProtocolAssembly,
            MessagesNamespace,
            InstrumentationMapNamespace,
            ArchitecturePolicies.Protocol.ContractsIndependent);

        AssertNamespaceShouldNotDependOn(
            ProtocolAssembly,
            InstrumentationMapNamespace,
            MessagesNamespace,
            ArchitecturePolicies.Protocol.ContractsIndependent);
    }

    [Fact]
    public void InstrumentationAndObservation_PublicApiSignatures_ShouldNotExposeGoogleProtobufTypes()
    {
        AssertSatisfied(PublicApiSignatureRule.ShouldNotExposeNamespace(
            [InstrumentationAssembly, ObservationAssembly],
            "Google.Protobuf",
            ArchitecturePolicies.Protocol.NoProtobufInPublicApi));
    }

    [Fact]
    public void TransportAndInfrastructureLayers_ShouldNotDependOn_ConcreteMessageTypes()
    {
        // Transport of Protocol and Infrastructure of Instrumentation / Observation are limited to
        // handling with generics + IProtocolMessage, and knowledge of concrete types is placed in the Application layer and the codec.
        var concreteMessageTypeNames = ProtocolAssembly.GetTypes()
            .Where(t => !t.IsInterface && typeof(IProtocolMessage).IsAssignableFrom(t))
            .Select(t => t.FullName!)
            .ToArray();

        ScanGuard.EnsureNotEmpty(concreteMessageTypeNames.Length, "Concrete message types to check");

        var infrastructureNamespaces = new[]
        {
            TransportNamespace,
            GetNamespacePrefix(typeof(RealtimeDebugger.Instrumentation.Infrastructure.Messaging.OutboundMessageQueue), segmentsToTrim: 1),
            GetNamespacePrefix(typeof(RealtimeDebugger.Observation.Infrastructure.Messaging.KestrelWebSocketServer), segmentsToTrim: 1),
        };

        var assemblies = new[] { ProtocolAssembly, InstrumentationAssembly, ObservationAssembly };

        foreach (var (assembly, infrastructureNamespace) in assemblies.Zip(infrastructureNamespaces))
        {
            AssertSatisfied(NamespaceDependencyRule.ShouldNotDependOnAny(
                assembly,
                infrastructureNamespace,
                concreteMessageTypeNames,
                ArchitecturePolicies.Protocol.InfrastructureNoConcreteMessages,
                excludedTypeNames: [nameof(ProtobufEnvelopeCodec)]));
        }
    }
}
