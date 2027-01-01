using RealtimeDebugger.DevCli.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs.Translations;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.SourceScan;

namespace RealtimeDebugger.Tests.Architecture.Docs;

/// <summary>Policy of the document checks (vocabulary of the backlog, size limits, index), and loading of the repository's documents.</summary>
public static class DocumentPolicy
{
    /// <summary>The authority for the vocabulary of columns and areas is docs/ja/development/backlog.md.</summary>
    public static readonly BacklogVocabulary Backlog = new(
        ListPath: "docs/ja/development/backlog.tsv",
        Columns: ["id", "領域", "種別", "題", "概要", "状態"],
        ProductAreas: ["計装の範囲", "実行活性（Layer 1）", "トレース（Layer 2）", "WaitPoint", "フライトレコーダー", "AI 連携", "横断基盤", "対応環境", "セキュリティ", "デバッガ UI"],
        ProductKinds: ["機能", "操作性", "制約の解消", "設計の見直し", "調査"],
        ToolingArea: "開発プロセス",
        ToolingKinds: ["道具", "手順", "文書"]);

    /// <summary>Folder where headings are unique between documents too (where product facts are laid out).</summary>
    public const string SharedHeadingFolder = "docs";

    /// <summary>Limits of a readable size (set by what the reader can take in, so there is one for all).</summary>
    public static readonly DocumentSizeLimits SizeLimits = new(Lines: 300, LineChars: 300, CellChars: 200);

    /// <summary>Documents written in Japanese. Everything else (READMEs, AGENTS.md) is English, where the same content takes about twice the characters.</summary>
    public static readonly string[] JapaneseDocuments = ["docs/ja/", "README.ja.md"];

    /// <summary>Limits for one document: the character limits are doubled for an English document, the line limit is the same.</summary>
    public static DocumentSizeLimits SizeLimitsOf(string path) =>
        JapaneseDocuments.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal))
            ? SizeLimits
            : SizeLimits with { LineChars = SizeLimits.LineChars * 2, CellChars = SizeLimits.CellChars * 2 };

    /// <summary>Index at the entrance, and the folders that must be reachable from the index.</summary>
    public const string IndexPath = "AGENTS.md";

    public static readonly string[] IndexedFolders = ["docs/ja", "dev/docs"];

    /// <summary>Pairs of translation and original, and the form of the mark, shared with <c>dotnet dev.cs docs stale</c>.</summary>
    public static readonly TranslationConvention TranslationConvention = new(
        Translations.ListPath, Translations.DocumentsFolder, Translations.OriginalsFolder,Translations.OriginalOf, Translations.MarkProblem);

    /// <summary>Test source searched for the marks of promises (except governance tests. Descriptions of rules and examples in self-tests are not counted as marks).</summary>
    public static IReadOnlyList<string> TestSources =>
        [.. Repository.Files.Where(file => file.StartsWith("tests/", StringComparison.Ordinal)
            && file.EndsWith(".cs", StringComparison.Ordinal) && !file.StartsWith("tests/Architecture/", StringComparison.Ordinal))];

    /// <summary>Ids of the backlog list (what a not-implemented mark may point to).</summary>
    public static IReadOnlySet<string> BacklogIds =>
        File.ReadAllLines(Path.Combine(FindRepositoryRoot(), Backlog.ListPath))
            .Skip(1)
            .Select(line => line.Split('\t')[0])
            .Where(id => id.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Documents whose role is to hold dates (source of measurement data). Only the date check is turned off.</summary>
    public static readonly string[] DatedDocuments = [];

    /// <summary>Documents whose wording is checked (documents written in Japanese. The English READMEs of tools and procedures are not checked).</summary>
    public static readonly string[] WordingCheckedDocuments = ["docs/ja/", "README.ja.md", "AGENTS.md", "CLAUDE.md", ".rtd/SKILL.md"];

    /// <summary>Documents already rewritten in ordinary technical Japanese, whose words are checked (<c>Arch.Docs.PlainWording</c>). Add a document here when it is rewritten.</summary>
    public static readonly string[] PlainWordingCheckedDocuments =
    [
        "README.ja.md", "docs/ja/README.md", "docs/ja/concepts/", "docs/ja/guide/", "docs/ja/internals/", "docs/ja/reference/", "docs/ja/security/",
        "docs/ja/development/backlog.md", "docs/ja/development/benchmarks.md", "docs/ja/development/coding-standards.md", "docs/ja/development/coding-standards-concurrency.md", "docs/ja/development/coding-standards-ui.md",
        "docs/ja/development/layer-policies.md", "docs/ja/development/module-structure.md", "docs/ja/development/testing.md",
    ];

    /// <summary>Documents the debugger writes into the user's repository (embedded in the tool). They are read there, without the rest of this repository.</summary>
    public static readonly string[] ShippedDocuments = [".rtd/SKILL.md"];

    /// <summary>
    /// Files of the document checks themselves. Names are not collected from them, and their references to documents are not checked either. This way the words and examples they write themselves (exception tables, self-tests, descriptions of the form of references)
    /// do not make a stale name in a document count as existing, and do not make a reference to a missing document red.
    /// </summary>
    private static readonly string[] InventoryExcluded =
    [
        "tests/Architecture/Docs/",
        "tests/Architecture/RuleSelfTests/DocsRuleSelfTests.cs",
        "tests/Architecture/Governance/Docs/",
        "tests/Architecture/Governance/Rules/Docs/DocumentReferenceRule.cs",
        "tests/Architecture/Governance/Rules/Code/CommentReferenceRule.cs",
    ];

    /// <summary>Code whose references to documents are checked (except the files of the document checks themselves).</summary>
    public static IReadOnlyList<string> CommentSources =>
        [.. CommentReferenceRule.Sources(Repository.Files).Where(file => !IsDocumentCheck(file))];

    private static bool IsDocumentCheck(string file) =>
        InventoryExcluded.Any(excluded => file.StartsWith(excluded, StringComparison.Ordinal));

    private static readonly Lazy<RepositoryDocuments> Loaded = new(Load);

    private static readonly Lazy<CodeInventory> LoadedInventory = new(LoadInventory);

    /// <summary>What the names and paths in documents are matched against (words of files other than md, the file list, .gitignore, subcommands of the development entry point).</summary>
    public static CodeInventory Inventory => LoadedInventory.Value;

    private static CodeInventory LoadInventory()
    {
        var root = FindRepositoryRoot();
        var files = Repository.Files;
        var words = CodeNameRule.CollectWords(files
            .Where(file => CodeNameRule.SourceExtensions.Any(extension => file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
            .Where(file => !IsDocumentCheck(file))
            .Select(file => File.ReadAllText(Path.Combine(root, file))));
        return new CodeInventory(words, files, paths => RepositoryFiles.Ignored(root, paths),
            RealtimeDebugger.DevCli.Entry.Commands.ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Files of the repository and classification of the documents (read only once across the tests).</summary>
    public static RepositoryDocuments Repository => Loaded.Value;

    private static RepositoryDocuments Load()
    {
        var root = FindRepositoryRoot();
        var files = RepositoryFiles.List(root);
        return new RepositoryDocuments(DocumentTree.OnDisk(root, files), files, DocumentSet.Classify(files));
    }
}

public sealed record RepositoryDocuments(DocumentTree Tree, IReadOnlyList<string> Files, IReadOnlyList<DocumentEntry> Documents);
