using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Architecture.Policies;
using RealtimeDebugger.Transformation.Public;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.SourceScan;
using UiServiceCollectionExtensions = RealtimeDebugger.UI.Public.ServiceCollectionExtensions;

namespace RealtimeDebugger.Tests.Architecture.Instrumentation;

/// <summary>
/// Instrumentation of self-observation (<c>RtdSelfObserve=true</c>) has not slipped into the artifacts of a normal build.
/// </summary>
/// <remarks>
/// Instrumentation rewrites the DLL itself, so if it slips in, what is distributed calls the instrumentation runtime. An instrumented build has its output separated into
/// <c>artifacts/self-observe/</c>, but the normal output is read directly so that a broken separation does not pass silently.
/// What is read is the product assemblies the tests reference, and the output of the host the tests do not reference (same configuration).
/// </remarks>
public class SelfObservationLeakTests
{
    /// <summary>Name of the instrumentation runtime. Self-observation inserts one with a suffix (<c>.Stable</c>), so it is checked by prefix match.</summary>
    private static readonly string RuntimeAssemblyNamePrefix = typeof(ProjectRuntimeInstanceBase).Assembly.GetName().Name!;

    private static readonly string Configuration =
        typeof(SelfObservationLeakTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";

    public static TheoryData<string> ProductAssemblies() => new(
        typeof(DebuggerHost).Assembly.Location,
        typeof(UiServiceCollectionExtensions).Assembly.Location,
        typeof(InstrumentationMapFile).Assembly.Location,
        typeof(AssemblyInstrumentationFacade).Assembly.Location,
        HostAssemblyPath());

    /// <summary>DLL of the host. Its name is the AssemblyName of the csproj, so it is looked up from the only runtimeconfig in the output.</summary>
    private static string HostAssemblyPath()
    {
        var hostDirectory = Path.Combine(FindRepositoryRoot(), "src", "Hosts", "App", "bin", Configuration);
        // There is one TFM directory (when the TFM is raised, the old one is removed)
        var runtimeConfig = Directory.EnumerateFiles(Directory.EnumerateDirectories(hostDirectory).Single(), "*.runtimeconfig.json").Single();
        return runtimeConfig[..^".runtimeconfig.json".Length] + ".dll";
    }

    [Theory]
    [MemberData(nameof(ProductAssemblies))]
    public void ProductAssembly_ShouldNotBeInstrumented(string assemblyPath)
    {
        Assert.True(File.Exists(assemblyPath), $"Not built: {assemblyPath}");
        using var stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();

        var runtimeReferences = metadata.AssemblyReferences
            .Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name))
            .Where(name => name.StartsWith(RuntimeAssemblyNamePrefix, StringComparison.Ordinal))
            .ToList();
        var embedsMap = metadata.ManifestResources
            .Any(handle => metadata.GetString(metadata.GetManifestResource(handle).Name) == InstrumentationMapFile.EmbeddedMapResourceName);

        var identity = ArchitecturePolicies.SelfObservation.ProductBuildIsNotInstrumented;
        Assert.True(
            runtimeReferences.Count == 0 && !embedsMap,
            $"{identity.Id}: {Path.GetFileName(assemblyPath)} is instrumented (references: [{string.Join(", ", runtimeReferences)}], embedded Map: {embedsMap}). {identity.FixGuidance}");
    }
}
