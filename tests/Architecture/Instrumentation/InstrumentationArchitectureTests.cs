using System.Reflection;
using RealtimeDebugger.Tests.Architecture.Policies;
using RealtimeDebugger.Instrumentation.Application;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using RealtimeDebugger.Protocol.Transport;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.TypeNamespaces;
using static RealtimeDebugger.Tests.Architecture.Support.ArchitectureTestHelpers;

namespace RealtimeDebugger.Tests.Architecture.Instrumentation;

public class InstrumentationArchitectureTests
{
    private static readonly Assembly InstrumentationAssembly =
        typeof(DebuggeeRuntimeOrchestrator).Assembly;

    private static readonly string ApplicationNamespace =
        GetNamespacePrefix(typeof(DebuggeeRuntimeOrchestrator));

    private static readonly string DomainNamespace =
        GetNamespacePrefix(typeof(ProjectRuntimeState), segmentsToTrim: 2);

    private static readonly string PublicNamespace =
        GetNamespacePrefix(typeof(ProjectRuntimeInstanceBase), segmentsToTrim: 1);

    private static readonly string InfrastructureNamespace =
        GetNamespacePrefix(typeof(WebSocketObservationChannel), segmentsToTrim: 1);

    private static readonly string CompositionNamespace =
        GetNamespacePrefix(typeof(RealtimeDebugger.Instrumentation.Composition.InstrumentationCompositionRoot));

    private static readonly string InfrastructureMessagingNamespace =
        GetNamespacePrefix(typeof(WebSocketObservationChannel));

    private static readonly string ProtocolTransportNamespace =
        GetNamespacePrefix(typeof(WebSocketMessageBroker));

    [Fact]
    public void Application_ShouldNotHaveDependencyOn_Composition() =>
        AssertNamespaceShouldNotDependOn(
            InstrumentationAssembly,
            ApplicationNamespace,
            CompositionNamespace,
            ArchitecturePolicies.Layering.ApplicationNoComposition);

    [Fact]
    public void Domain_ShouldNotHaveDependencyOn_Public() =>
        AssertNamespaceShouldNotDependOn(
            InstrumentationAssembly,
            DomainNamespace,
            PublicNamespace,
            ArchitecturePolicies.Layering.DomainNoPublic);

    [Fact]
    public void Domain_ShouldNotHaveDependencyOn_Application() =>
        AssertNamespaceShouldNotDependOn(
            InstrumentationAssembly,
            DomainNamespace,
            ApplicationNamespace,
            ArchitecturePolicies.Layering.DomainNoApplication);

    [Fact]
    public void Domain_ShouldNotHaveDependencyOn_Infrastructure() =>
        AssertNamespaceShouldNotDependOn(
            InstrumentationAssembly,
            DomainNamespace,
            InfrastructureNamespace,
            ArchitecturePolicies.Layering.DomainNoInfrastructure);

    [Fact]
    public void Domain_ShouldNotHaveDependencyOn_TaskAsynchrony() =>
        // For the execution context, the handle of Infrastructure is passed as an opaque token VO (CaptureContextToken).
        AssertNamespaceShouldNotDependOn(
            InstrumentationAssembly,
            DomainNamespace,
            typeof(System.Threading.Tasks.Task).Namespace!,
            ArchitecturePolicies.Layering.DomainNoTaskAsynchrony);

    [Fact]
    public void Domain_ShouldNotHaveDependencyOn_SynchronizationContext() =>
        AssertNamespaceShouldNotDependOn(
            InstrumentationAssembly,
            DomainNamespace,
            typeof(System.Threading.SynchronizationContext).FullName!,
            ArchitecturePolicies.Layering.DomainNoSynchronizationContext);

    [Fact]
    public void InfrastructureMessaging_ShouldNotHaveDependencyOn_Application() =>
        AssertNamespaceShouldNotDependOn(
            InstrumentationAssembly,
            InfrastructureMessagingNamespace,
            ApplicationNamespace,
            ArchitecturePolicies.Layering.InfrastructureMessagingNoApplication);

    [Fact]
    public void Application_ShouldNotHaveDependencyOn_ProtocolTransport() =>
        AssertNamespaceShouldNotDependOn(
            InstrumentationAssembly,
            ApplicationNamespace,
            ProtocolTransportNamespace,
            ArchitecturePolicies.Layering.ApplicationNoProtocolTransport);
}
