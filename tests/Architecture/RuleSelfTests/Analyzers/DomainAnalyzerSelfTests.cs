using Microsoft.CodeAnalysis;
using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Analyzers.Domain;
using static RealtimeDebugger.Tests.Architecture.Support.AnalyzerRunner;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests.Analyzers;

/// <summary>Allowed and forbidden examples of role tags of the domain layer (RTD1501) and shapes to avoid (RTD1503) (Analyzer self-tests).</summary>
public class DomainAnalyzerSelfTests
{
    private const string DomainPath = "/repo/src/Observation/Domain/Models/Sample.cs";
    private const string OtherDomainPath = "/repo/src/Observation/Domain/Models/SamplePart.cs";
    private const string ApplicationPath = "/repo/src/Observation/Application/Sample.cs";

    /// <summary>Attribute and enum of role tags (a module holds them as internal types. The Analyzer checks by name). Placed outside the domain layer.</summary>
    private const string RoleStub = """
        namespace RealtimeDebugger.Governance
        {
            internal enum DomainRole { AggregateRoot, Entity, ValueObject }

            [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Struct | System.AttributeTargets.Enum | System.AttributeTargets.Interface)]
            internal sealed class DomainRoleAttribute(DomainRole role) : System.Attribute
            {
                public DomainRole Role { get; } = role;
            }
        }
        """;

    private const string RoleStubPath = "/repo/src/Governance/DomainRoleAttribute.cs";

    private static readonly DomainTypeShapeAnalyzer Analyzer = new();

    [Fact]
    public async Task RoleTag_ShouldBeRequired_OnTopLevelDomainTypes()
    {
        const string Source = """
            using RealtimeDebugger.Governance;

            namespace Sample.Domain;

            /// <summary>Has the tag.</summary>
            [DomainRole(DomainRole.ValueObject)]
            public sealed record Tagged(int Value);

            /// <summary>
            /// Read even next to other attributes.
            /// </summary>
            [DomainRole(DomainRole.Entity)]
            [System.Serializable]
            public sealed class TaggedWithAttribute
            {
                /// <summary>Nested types are out of scope.</summary>
                public sealed class Nested { }
            }

            /// <summary>Does not have the tag.</summary>
            public enum Untagged { None }

            public interface NoDocComment { }

            /// <summary>[VO] A string written in the summary is not a role tag.</summary>
            public sealed record TaggedOnlyInSummary(int Value);
            """;

        var diagnostics = await RunWithStubAsync(Source, DomainPath);

        Assert.Equal(
            ["No role tag: Sample.Domain.Untagged", "No role tag: Sample.Domain.NoDocComment", "No role tag: Sample.Domain.TaggedOnlyInSummary"],
            diagnostics.Select(Reason));
        Assert.All(diagnostics, diagnostic => Assert.Equal(GovernanceRules.Domain.RoleTagRequired.Id, diagnostic.Id));
        Assert.Empty(await RunWithStubAsync(Source, ApplicationPath));
    }

    [Fact]
    public async Task RoleTag_ShouldBeSatisfied_ByAnyPartialDeclaration()
    {
        const string Tagged = """
            using RealtimeDebugger.Governance;

            namespace Sample.Domain;

            /// <summary>The tag on one of the declarations is enough.</summary>
            [DomainRole(DomainRole.AggregateRoot)]
            public sealed partial class Aggregate { }
            """;
        const string Untagged = """
            namespace Sample.Domain;

            public sealed partial class Aggregate { }
            """;

        Assert.Empty(await RunAsync(Analyzer, [(Tagged, DomainPath), (Untagged, OtherDomainPath), (RoleStub, RoleStubPath)], ModuleAssemblyName));
    }

    [Fact]
    public async Task AvoidedShapes_ShouldBeReported_ForDomainTypeNames()
    {
        const string Source = """
            using RealtimeDebugger.Governance;

            namespace Sample.Domain;

            /// <summary>Shape to avoid.</summary>
            [DomainRole(DomainRole.ValueObject)]
            public sealed record ProcessInfo(int Id);

            /// <summary>A name that is only the suffix is not the shape.</summary>
            [DomainRole(DomainRole.ValueObject)]
            public sealed record Context(int Id);
            """;

        var diagnostic = Assert.Single(await RunWithStubAsync(Source, DomainPath));
        Assert.Equal(GovernanceRules.Domain.AvoidedShapes.Id, diagnostic.Id);
        Assert.Equal("Sample.Domain.ProcessInfo: shape to avoid XxxInfo", Reason(diagnostic));
    }

    private static Task<IReadOnlyList<Diagnostic>> RunWithStubAsync(string source, string path) =>
        RunAsync(Analyzer, [(source, path), (RoleStub, RoleStubPath)], ModuleAssemblyName);
}
