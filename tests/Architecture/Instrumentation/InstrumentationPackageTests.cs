using System.Xml.Linq;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.SourceScan;

namespace RealtimeDebugger.Tests.Architecture.Instrumentation;

/// <summary>
/// The packages referenced by the instrumentation, and by the Protocol bundled in the instrumentation package, are only those in the allowed table.
/// </summary>
/// <remarks>
/// The instrumentation enters the process of the user's app, so the versions of the dependencies it brings in conflict with those of the app. They are held as an allowed table, not as forbidden names,
/// so that a reason is written each time one is added. Transitive dependencies are determined by the direct ones, so only direct references are checked.
/// </remarks>
public class InstrumentationPackageTests
{
    private static readonly string[] Projects =
    [
        "src/Instrumentation/RealtimeDebugger.Instrumentation.csproj",
        "src/Protocol/RealtimeDebugger.Protocol.csproj",
    ];

    /// <summary>Allowed packages and the reasons.</summary>
    private static readonly Dictionary<string, string> AllowedPackages = new(StringComparer.Ordinal)
    {
        ["Google.Protobuf"] = "Encoding between the debuggee and the debugger. Removing it is deferred (B337)",
        ["Grpc.Tools"] = "Generation from messages.proto. At build time only (PrivateAssets)",
        ["System.Text.Json"] = "Reads the Instrumentation Map. Supplements the BCL (built in on .NET)",
        ["System.Threading.Channels"] = "Send queue. Supplements the BCL (built in on .NET)",
        ["Microsoft.Bcl.TimeProvider"] = "Replacement of the clock. Supplements the BCL (forwarded to the built-in type on .NET 8 or later)",
        ["Microsoft.Bcl.AsyncInterfaces"] = "IAsyncDisposable for netstandard2.0. Supplements the BCL (forwarded to the built-in type on .NET). Referenced directly because it does not flow transitively to .NET users",
    };

    [Fact]
    public void InstrumentationAndProtocol_ShouldReferenceOnlyAllowedPackages()
    {
        var root = FindRepositoryRoot();
        var references = Projects
            .SelectMany(project => XDocument.Load(Path.Combine(root, project))
                .Descendants("PackageReference")
                .Select(reference => (Project: project, Package: reference.Attribute("Include")!.Value)))
            .ToList();
        ScanGuard.EnsureNotEmpty(references.Count, "Package references of Instrumentation and Protocol");

        var violations = references
            .Where(reference => !AllowedPackages.ContainsKey(reference.Package))
            .Select(reference => $"{reference.Project} ({reference.Package})")
            .ToList();

        // The table points to references that exist (no row of a removed dependency stays in the table)
        Assert.Equal(
            AllowedPackages.Keys.Order(StringComparer.Ordinal),
            references.Select(reference => reference.Package).Distinct().Intersect(AllowedPackages.Keys).Order(StringComparer.Ordinal));

        var identity = ArchitecturePolicies.Instrumentation.CarriesOnlyAllowedPackages;
        Assert.True(
            violations.Count == 0,
            $"[{identity.Id}] {identity.Description}\n" +
            $"Violations:\n{string.Join("\n", violations.Select(violation => "  " + violation))}\n" +
            $"Rule: search the documents for {identity.Id} to read the rule\n" +
            $"Fix: {identity.FixGuidance}");
    }
}
