using RealtimeDebugger.Tests.Architecture.Governance.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Support.ArchitectureTestHelpers;

namespace RealtimeDebugger.Tests.Architecture.Docs;

/// <summary>References of documents (links, headings, backlog ids), the shape of the backlog table, and the classification of documents. Shows drift of documents in the tests run during work.</summary>
public class DocumentReferenceTests
{
    [Fact]
    public void LinksAndHeadingReferences_ShouldResolve()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(DocumentReferenceRule.Scan(repository.Tree, repository.Documents, ArchitecturePolicies.Docs.ReferencesResolve));
    }

    [Fact]
    public void ShippedDocuments_ShouldNotPointOutsideTheirFolder()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(ShippedGuideRule.Scan(repository.Tree, DocumentPolicy.ShippedDocuments, ArchitecturePolicies.Docs.ShippedGuideSelfContained));
    }

    [Fact]
    public void Backlog_ShouldBeWellFormed()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(BacklogRule.Scan(repository.Tree, repository.Documents, DocumentPolicy.Backlog, ArchitecturePolicies.Docs.BacklogWellFormed));
    }

    /// <summary>Classification is decided by rules, so this fixes where representative documents go (stops the rules from breaking so that everything becomes a record and nothing is checked).</summary>
    [Theory]
    [InlineData("AGENTS.md", DocumentKind.Current)]
    [InlineData("docs/ja/internals/architecture.md", DocumentKind.Current)]
    public void RepresentativeDocuments_ShouldBeClassifiedByRule(string path, DocumentKind expected)
    {
        var entry = Assert.Single(DocumentPolicy.Repository.Documents, document => document.Path == path);
        Assert.Equal(expected, entry.Kind);
    }
}
