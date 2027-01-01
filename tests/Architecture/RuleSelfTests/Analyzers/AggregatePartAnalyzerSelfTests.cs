using Microsoft.CodeAnalysis;
using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Analyzers.Domain;
using static RealtimeDebugger.Tests.Architecture.Support.AnalyzerRunner;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests.Analyzers;

/// <summary>Allowed and forbidden examples of not letting internal parts of an aggregate out of the domain layer (RTD1504) and of aggregates not holding domain services (RTD1505) (Analyzer self-tests).</summary>
public class AggregatePartAnalyzerSelfTests
{
    private const string DomainPath = "/repo/src/Observation/Domain/Models/Sample.cs";
    private const string ApplicationPath = "/repo/src/Observation/Application/Sample.cs";
    private const string RoleStubPath = "/repo/src/Governance/DomainRoleAttribute.cs";

    private const string RoleStub = """
        namespace RealtimeDebugger.Governance
        {
            internal enum DomainRole { AggregateRoot, Entity, AggregatePart, DomainService }

            [System.AttributeUsage(System.AttributeTargets.Class)]
            internal sealed class DomainRoleAttribute(DomainRole role) : System.Attribute
            {
                public DomainRole Role { get; } = role;
            }
        }
        """;

    /// <summary>Domain layer: the form where the aggregate root holds a part privately, and an entry point that returns the part as it is (<c>Leaked</c>).</summary>
    private const string Domain = """
        using RealtimeDebugger.Governance;

        namespace Sample.Domain;

        [DomainRole(DomainRole.AggregatePart)]
        internal sealed class Part
        {
            public int Count { get; set; }
            public void Add() => Count++;
        }

        [DomainRole(DomainRole.AggregatePart)]
        internal sealed class Ring<T>
        {
            public int Capacity => 1;
        }

        [DomainRole(DomainRole.Entity)]
        internal sealed class Child
        {
            public int Count => 0;
        }

        [DomainRole(DomainRole.AggregateRoot)]
        internal sealed class Root
        {
            private readonly Part _part = new();
            public Part Leaked => _part;
            public Ring<int> LeakedRing { get; } = new();
            public Child Child { get; } = new();
            public void Add() => _part.Add();
            public int Count => _part.Count;
        }
        """;

    private static readonly AggregatePartConfinementAnalyzer Analyzer = new();

    [Fact]
    public async Task Parts_ShouldBeFree_InsideDomain()
    {
        Assert.Empty(await RunBothAsync(Domain, string.Empty));
    }

    [Fact]
    public async Task Parts_ShouldBeReported_WhenPublic()
    {
        const string PublicPart = """
            using RealtimeDebugger.Governance;

            namespace Sample.Domain.Other;

            [DomainRole(DomainRole.AggregatePart)]
            public sealed class PublicPart { }
            """;

        var diagnostics = await RunAsync(Analyzer, [(PublicPart, DomainPath), (RoleStub, RoleStubPath)], ModuleAssemblyName);

        Assert.Equal(["Public part: Sample.Domain.Other.PublicPart"], diagnostics.Select(Reason));
    }

    [Fact]
    public async Task Parts_ShouldBeReported_WhenDeclaredOutsideDomain()
    {
        const string Application = """
            using System.Collections.Generic;
            using Sample.Domain;

            namespace Sample.Application;

            internal sealed class Service
            {
                private readonly Part? _field;
                private Dictionary<int, Part> Map { get; } = [];
                private Ring<int>[] Rings(Part part) => [];
                private Child Allowed(Root root) => root.Child;
            }
            """;

        var diagnostics = await RunBothAsync(Domain, Application);

        Assert.Equal(
            ["Part in the type of a declaration: Part (_field)", "Part in the type of a declaration: Part (Map)", "Part in the type of a declaration: Ring (Rings)", "Part in the type of a declaration: Part (part)"],
            diagnostics.Select(Reason));
    }

    [Fact]
    public async Task Parts_ShouldBeReported_WhenUsedOutsideDomain()
    {
        const string Application = """
            using Sample.Domain;

            namespace Sample.Application;

            internal sealed class Service
            {
                /// <summary>Pointing to <see cref="Part"/> in a comment is allowed.</summary>
                public int ThroughRoot(Root root)
                {
                    root.Add();
                    return root.Count + root.Child.Count;
                }

                public int Direct(Root root)
                {
                    var part = root.Leaked;
                    part.Add();
                    return part.Count + root.LeakedRing.Capacity + new Part().Count;
                }
            }
            """;

        var diagnostics = await RunBothAsync(Domain, Application);

        Assert.Equal(
            [
                "Use of a part: Part.Add",
                "Use of a part: Part.Count",
                "Use of a part: Ring.Capacity",
                "Use of a part: Part.Count",
                "Use of a part: Part.new",
            ],
            diagnostics.Select(Reason));
        Assert.All(diagnostics, diagnostic => Assert.Equal(GovernanceRules.Domain.AggregatePartsConfined.Id, diagnostic.Id));
    }

    [Fact]
    public async Task Services_ShouldBeReported_WhenHeldByAggregateSide()
    {
        const string Source = """
            using RealtimeDebugger.Governance;

            namespace Sample.Domain;

            [DomainRole(DomainRole.DomainService)]
            internal sealed class Formatter { }

            [DomainRole(DomainRole.DomainService)]
            internal sealed class Compiler(Formatter formatter)
            {
                private readonly Formatter _formatter = formatter;
            }

            [DomainRole(DomainRole.AggregateRoot)]
            internal sealed class Holder
            {
                private Formatter? _remembered;
                public Compiler? Auto { get; set; }
                public int Use(Formatter formatter) => formatter.GetHashCode();
            }

            [DomainRole(DomainRole.AggregatePart)]
            internal sealed class PartHolder
            {
                private readonly Formatter[] _many = [];
            }
            """;

        var diagnostics = await RunAsync(
            new AggregateServiceFieldAnalyzer(), [(Source, DomainPath), (RoleStub, RoleStubPath)], ModuleAssemblyName);

        Assert.Equal(
            ["Holder._remembered holds Formatter", "Holder.Auto holds Compiler", "PartHolder._many holds Formatter"],
            diagnostics.Select(Reason));
        Assert.All(diagnostics, diagnostic => Assert.Equal(GovernanceRules.Domain.AggregatesHoldNoServices.Id, diagnostic.Id));
    }

    private static Task<IReadOnlyList<Diagnostic>> RunBothAsync(string domain, string application) =>
        RunAsync(Analyzer, [(domain, DomainPath), (application, ApplicationPath), (RoleStub, RoleStubPath)], ModuleAssemblyName);
}
