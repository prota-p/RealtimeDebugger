using System.Reflection;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;
using RealtimeDebugger.Tests.Architecture.Policies;
using RealtimeDebugger.Protocol.Transport;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.TypeNamespaces;
using static RealtimeDebugger.Tests.Architecture.Support.ArchitectureTestHelpers;

namespace RealtimeDebugger.Tests.Architecture.Observation;

public class ObservationArchitectureTests
{
    private static readonly Assembly ObservationAssembly =
        typeof(RealtimeDebugger.Observation.Domain.Models.Processes.ObservedProcess).Assembly;

    private static readonly string DomainNamespace =
        GetNamespacePrefix(typeof(RealtimeDebugger.Observation.Domain.Models.Processes.ObservedProcess), segmentsToTrim: 2);

    private static readonly string PublicNamespace =
        GetNamespacePrefix(typeof(RealtimeDebugger.Observation.Public.DebuggerHost));

    private static readonly string ApplicationNamespace =
        GetNamespacePrefix(typeof(RealtimeDebugger.Observation.Application.DebuggerRuntimeOrchestrator));

    private static readonly string ApplicationObservationConfigurationNamespace =
        typeof(RealtimeDebugger.Observation.Application.ObservationConfiguration.IObservationConfigurationMessageSender).Namespace!;

    private static readonly string ApplicationSessionNamespace =
        typeof(RealtimeDebugger.Observation.Application.Session.ISessionFileWriter).Namespace!;

    private static readonly string ApplicationRecordingNamespace =
        typeof(RealtimeDebugger.Observation.Application.Recording.IRecordingStore).Namespace!;

    private static readonly string InfrastructureNamespace =
        GetNamespacePrefix(typeof(RealtimeDebugger.Observation.Infrastructure.Messaging.KestrelWebSocketServer), segmentsToTrim: 1);

    private static readonly string ProtocolTransportNamespace =
        GetNamespacePrefix(typeof(WebSocketMessageBroker));

    [Fact]
    public void Domain_ShouldNotHaveDependencyOn_Application() =>
        AssertNamespaceShouldNotDependOn(
            ObservationAssembly,
            DomainNamespace,
            ApplicationNamespace,
            ArchitecturePolicies.Layering.DomainNoApplication);

    [Fact]
    public void Domain_ShouldNotHaveDependencyOn_Infrastructure() =>
        AssertNamespaceShouldNotDependOn(
            ObservationAssembly,
            DomainNamespace,
            InfrastructureNamespace,
            ArchitecturePolicies.Layering.DomainNoInfrastructure);

    [Fact]
    public void Domain_ShouldNotHaveDependencyOn_ProtocolTransport() =>
        AssertNamespaceShouldNotDependOn(
            ObservationAssembly,
            DomainNamespace,
            ProtocolTransportNamespace,
            ArchitecturePolicies.Layering.DomainNoProtocolTransport);

    [Fact]
    public void Domain_ShouldNotHaveDependencyOn_TaskAsynchrony() =>
        AssertNamespaceShouldNotDependOn(
            ObservationAssembly,
            DomainNamespace,
            typeof(System.Threading.Tasks.Task).Namespace!,
            ArchitecturePolicies.Layering.DomainNoTaskAsynchrony);

    [Fact]
    public void Domain_ShouldNotHaveDependencyOn_SynchronizationContext() =>
        AssertNamespaceShouldNotDependOn(
            ObservationAssembly,
            DomainNamespace,
            typeof(System.Threading.SynchronizationContext).FullName!,
            ArchitecturePolicies.Layering.DomainNoSynchronizationContext);

    /// <summary>By the line "values = Domain, results and mappings = Public", only the types that can be reached from the public surface are public in Domain (module-structure.md「Domain と Public の分担」).</summary>
    [Fact]
    public void DomainPublicTypes_ShouldBeReachableFrom_PublicSurface() =>
        AssertSatisfied(PublicSurfaceReachabilityRule.ShouldBeReachableFrom(
            ObservationAssembly,
            PublicNamespace,
            DomainNamespace,
            ArchitecturePolicies.Domain.PublicTypesReachableFromPublicSurface));

    [Fact]
    public void ApplicationObservationConfiguration_ShouldNotHaveDependencyOn_Infrastructure() =>
        AssertNamespaceShouldNotDependOn(
            ObservationAssembly,
            ApplicationObservationConfigurationNamespace,
            InfrastructureNamespace,
            ArchitecturePolicies.Layering.ObservationConfigurationUseCaseNoInfrastructure);

    [Fact]
    public void ApplicationSession_ShouldNotHaveDependencyOn_Infrastructure() =>
        AssertNamespaceShouldNotDependOn(
            ObservationAssembly,
            ApplicationSessionNamespace,
            InfrastructureNamespace,
            ArchitecturePolicies.Layering.SessionUseCaseNoInfrastructure);

    [Fact]
    public void ApplicationRecording_ShouldNotHaveDependencyOn_Infrastructure() =>
        AssertNamespaceShouldNotDependOn(
            ObservationAssembly,
            ApplicationRecordingNamespace,
            InfrastructureNamespace,
            ArchitecturePolicies.Layering.RecordingUseCaseNoInfrastructure);
}
