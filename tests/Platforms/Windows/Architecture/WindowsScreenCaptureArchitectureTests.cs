using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.WindowsScreenCapture;
using ObservationModels = RealtimeDebugger.Observation.Domain.Models;
using RealtimeDebugger.Tests.Architecture.Governance.NetArch;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.SourceScan;

namespace RealtimeDebugger.Tests.Platforms.Windows.Architecture;

/// <summary>
/// The placement rules of WindowsScreenCapture (module-structure.md「WindowsScreenCapture（外部観測の Windows 実装）」).
/// The layer projects (`net10.0`) cannot reference this module because of the TFM, so this OS project checks the dependency direction
/// (rules that read source are checked by the Analyzer in the build of this module).
/// </summary>
public sealed class WindowsScreenCaptureArchitectureTests
{
    /// <summary>The root namespace of the module (= the assembly name).</summary>
    private static readonly string ModuleNamespace = typeof(WindowsScreenshotCapturer).Assembly.GetName().Name!;

    private static readonly string ObservationNamespace = typeof(IScreenshotCapture).Assembly.GetName().Name!;

    private static readonly string ObservationModelsNamespace =
        $"{ObservationNamespace}.{nameof(RealtimeDebugger.Observation.Domain)}.{nameof(RealtimeDebugger.Observation.Domain.Models)}";

    /// <remarks>
    /// The namespaces of Observation are built with <c>nameof</c> (many Domain types are internal and <c>typeof</c> cannot be used, but the namespace names can be looked up).
    /// UI is not referenced from this project, so it is derived from the file name of the module's csproj (= the assembly name = the root namespace).
    /// </remarks>
    public static TheoryData<string> ForbiddenObservationNamespaces() => new(
        $"{ObservationNamespace}.{nameof(RealtimeDebugger.Observation.Application)}",
        $"{ObservationNamespace}.{nameof(RealtimeDebugger.Observation.Infrastructure)}",
        $"{ObservationModelsNamespace}.{nameof(ObservationModels.ObservationConfiguration)}",
        $"{ObservationModelsNamespace}.{nameof(ObservationModels.ExecutionActivity)}",
        $"{ObservationModelsNamespace}.{nameof(ObservationModels.FlightRecorder)}",
        $"{ObservationModelsNamespace}.{nameof(ObservationModels.Processes)}",
        $"{ObservationModelsNamespace}.{nameof(ObservationModels.Recording)}",
        $"{ObservationModelsNamespace}.{nameof(ObservationModels.Trace)}",
        ModuleAssemblyName("Protocol"),
        ModuleAssemblyName("UI"));

    [Theory]
    [MemberData(nameof(ForbiddenObservationNamespaces))]
    public void Module_ShouldNotDependOn_ObservationInternalsOrOtherModules(string forbiddenNamespace)
    {
        var result = NamespaceDependencyRule.ShouldNotDependOn(
            typeof(WindowsScreenshotCapturer).Assembly,
            ModuleNamespace,
            forbiddenNamespace,
            ArchitecturePolicies.WindowsScreenCapture.DependsOnObservationPublicOnly);

        Assert.True(result.IsSatisfied, result.FailureMessage);
    }

    private static string ModuleAssemblyName(string moduleName) =>
        ModuleRoots.AssemblyName(Path.Combine(FindRepositoryRoot(), "src", moduleName));
}
