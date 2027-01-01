using System.Reflection;
using Microsoft.CodeAnalysis;
using RealtimeDebugger.DevCli.Docs;
using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs.Translations;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Support.ArchitectureTestHelpers;

namespace RealtimeDebugger.Tests.Architecture.Docs;

/// <summary>Content of the documents of the current rules (names not in the code, duplicated headings, forms that must not be written). Shows during work that only the documents became stale.</summary>
public class DocumentContentTests
{
    [Fact]
    public void CodeNamesAndPaths_ShouldExistInRepository()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(CodeNameRule.Scan(repository.Tree, repository.Documents, DocumentPolicy.Inventory,
            DocumentExceptionTables.CodeNames, ArchitecturePolicies.Docs.CodeNamesExist));
    }

    [Fact]
    public void RuleIds_ShouldBeWrittenInDocuments_AndDocumentIdsShouldHaveRules()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(RuleCatalogDocumentedRule.Scan(repository.Tree, repository.Documents, RuleCatalog(),
            ArchitecturePolicies.Docs.RulesDocumented));
    }

    /// <summary>All the IDs of the governance rules (Policies of the rules that check artifacts, and diagnostics of the Analyzer that reads source).</summary>
    private static IReadOnlyCollection<string> RuleCatalog()
    {
        var policies = typeof(ArchitecturePolicies).GetNestedTypes()
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(field => field.FieldType == typeof(RuleIdentity))
            .Select(field => ((RuleIdentity)field.GetValue(null)!).Id);
        var analyzers = typeof(GovernanceRules).GetNestedTypes()
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(field => field.FieldType == typeof(DiagnosticDescriptor))
            .Select(field => GovernanceRules.ArchId((DiagnosticDescriptor)field.GetValue(null)!));
        return policies.Concat(analyzers).ToHashSet(StringComparer.Ordinal);
    }

    [Fact]
    public void CodeReferencesToDocuments_ShouldResolve()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(CommentReferenceRule.Scan(repository.Tree, repository.Documents, DocumentPolicy.CommentSources,
            ArchitecturePolicies.Docs.CommentReferencesResolve));
    }

    [Fact]
    public void Headings_ShouldBeUnique()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(HeadingUniquenessRule.Scan(repository.Tree, repository.Documents, DocumentPolicy.SharedHeadingFolder,
            DocumentExceptionTables.Headings, ArchitecturePolicies.Docs.HeadingsUnique));
    }

    [Fact]
    public void CurrentDocuments_ShouldBeReadableInOneGo()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(DocumentSizeRule.Scan(repository.Tree, repository.Documents, DocumentPolicy.SizeLimitsOf,
            DocumentExceptionTables.Sizes, ArchitecturePolicies.Docs.DocumentsReadable));
    }

    [Fact]
    public void Index_ShouldCoverCurrentDocuments()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(IndexCoverageRule.Scan(repository.Tree, repository.Documents, DocumentPolicy.IndexPath,
            DocumentPolicy.IndexedFolders, ArchitecturePolicies.Docs.IndexCovers));
    }

    [Fact]
    public void Translations_ShouldBeListedAndNameTheirOriginals()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(TranslationListRule.Scan(repository.Tree, repository.Documents, DocumentPolicy.TranslationConvention,
            ArchitecturePolicies.Docs.TranslationsListed));
    }

    [Fact]
    public void Documents_ShouldNotNameEachOtherAsAuthority()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(AuthorityDirectionRule.Scan(repository.Tree, repository.Documents, DocumentExceptionTables.Authorities,
            ArchitecturePolicies.Docs.AuthorityNotCircular));
    }

    [Fact]
    public void Documents_ShouldNotRepeatTheSameSentence()
    {
        var repository = DocumentPolicy.Repository;
        // A translation repeats the formulas of its original, so only the originals are compared
        var originals = repository.Documents.Where(document => Translations.OriginalOf(document.Path) is null).ToList();
        AssertSatisfied(DuplicateSentenceRule.Scan(repository.Tree, originals, DocumentExceptionTables.DuplicateSentences,
            ArchitecturePolicies.Docs.NoDuplicateSentences));
    }

    [Fact]
    public void Unimplemented_ShouldCarryABacklogId()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(UnimplementedMarkRule.Scan(repository.Tree, repository.Documents, DocumentPolicy.BacklogIds,
            DocumentExceptionTables.Unimplemented, ArchitecturePolicies.Docs.UnimplementedMarked));
    }

    [Fact]
    public void Promises_ShouldBeGuardedByTests_AndTestsShouldNameExistingPromises()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(SpecPromiseRule.Scan(repository.Tree, repository.Documents, DocumentPolicy.TestSources,
            ArchitecturePolicies.Docs.PromisesTested));
    }

    [Fact]
    public void RewrittenDocuments_ShouldUseOrdinaryTechnicalWords()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(PlainWordingRule.Scan(repository.Tree, repository.Documents, DocumentPolicy.PlainWordingCheckedDocuments,
            DocumentExceptionTables.PlainWording, ArchitecturePolicies.Docs.PlainWording));
    }

    [Fact]
    public void CurrentDocuments_ShouldNotCarryLineNumbersAbsolutePathsOrDates()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(ForbiddenFormRule.Scan(repository.Tree, repository.Documents, DocumentPolicy.DatedDocuments,
            DocumentPolicy.WordingCheckedDocuments, DocumentExceptionTables.ForbiddenForms, ArchitecturePolicies.Docs.NoForbiddenForms));
    }
}
