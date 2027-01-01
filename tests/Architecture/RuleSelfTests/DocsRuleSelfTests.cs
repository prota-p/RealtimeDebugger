using RealtimeDebugger.Tests.Architecture.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs.Translations;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests;

/// <summary>Self-tests of the detection mechanism of the document rules (places allowed and forbidden examples in an in-memory tree, and fixes that there are neither vacuous passes nor false detections).</summary>
public class DocsRuleSelfTests
{
    private const string Architecture = """
        # アーキテクチャ

        ## 観測事実の保持と取り出し

        ### 窓の外の値

        ## UI（デバッガ UI）
        """;

    [Fact]
    public void ReferenceRule_ShouldFindBrokenAndOutsideReferences_ButNotExamplesOrWebLinks()
    {
        const string Agents = """
            # AGENTS

            - [architecture](docs/architecture.md) と [フォルダ](docs/) と [外](https://example.com)
            - [architecture.md](docs/architecture.md)「観測事実の保持と取り出し > 窓の外の値」
            - architecture.md「UI」と `.rtd/README.md`「Access Token」
            - 書き方の例: `x.md「見出し」` と `[x.md](path)「見出し」` と `[x](missing.md)`

            ```
            [コードの中](missing.md) と architecture.md「無い見出し」
            ```
            """;
        const string Broken = """
            # 切れた参照

            [無い](missing.md)
            architecture.md「無い見出し」
            [architecture.md](architecture.md)「観測事実の保持と取り出し > UI」
            README.md「Access Token」
            removed.md「何か」
            [隣](../../Other/README.md)
            ../../Other/x.md「何か」
            """;
        var tree = Tree(
            ("AGENTS.md", Agents),
            ("docs/architecture.md", Architecture),
            (".rtd/README.md", "# RTD\n\n## Access Token\n"),
            ("README.md", "# 製品\n"),
            ("docs/broken.md", Broken),
            ("docs/tasks/done/old.md", "[消えた](gone.md) removed.md「何か」\n"));
        var documents = Classify("AGENTS.md", "docs/architecture.md", ".rtd/README.md", "README.md", "docs/broken.md", "docs/tasks/done/old.md");

        var findings = DocumentReferenceRule.Find(tree, documents);

        // Returns links first and heading references after
        Assert.Equal(
        [
            "docs/broken.md:3",
            "docs/broken.md:8",
            "docs/broken.md:4",
            "docs/broken.md:5",
            "docs/broken.md:6",
            "docs/broken.md:7",
            "docs/broken.md:9",
        ], findings.Select(finding => finding.Location));
        Assert.Contains("outside the repository", findings[1].Reason);
        Assert.Contains("Write the path", findings[4].Reason);
        Assert.Contains("No document has that name", findings[5].Reason);
        Assert.Contains("outside the repository", findings[6].Reason);
    }

    [Fact]
    public void DocumentReferenceRule_ShouldCheckTheAnchorOfALink()
    {
        const string Guide = """
            # Guide

            ## Which builds are instrumented

            ## 5. Constraints in the browser (WebAssembly)

            ## 観測設定の `SoT` と入口

            [ok](#which-builds-are-instrumented) [ok](guide.md#5-constraints-in-the-browser-webassembly) [ok](guide.md#観測設定の-sot-と入口)
            [broken](#Which-builds) [broken](guide.md#constraints)
            [not a document](../src/a.cs#L3) [outside](https://example.com/x.md#nothing)
            """;
        var tree = Tree(("docs/guide.md", Guide), ("src/a.cs", "class A;\n"));
        var documents = Classify("docs/guide.md");

        var findings = DocumentReferenceRule.Find(tree, documents);

        Assert.Equal(["docs/guide.md:10", "docs/guide.md:10"], findings.Select(finding => finding.Location));
        Assert.All(findings, finding => Assert.Contains("no heading with that anchor", finding.Reason));
    }

    [Fact]
    public void DocumentReferenceRule_ShouldResolvePathByUniqueEnding()
    {
        const string Source = """
            # 参照

            ui/problems.md「問題の表示」
            ui/problems.md「無い見出し」
            ui/values.md「行の順序」
            ui/missing.md「何か」
            """;
        var tree = Tree(
            ("docs/source.md", Source),
            ("docs/reference/ui/problems.md", "# 問題\n\n## 問題の見せ方\n"),
            ("docs/reference/ui/values.md", "# 値\n\n## 並び\n"),
            ("docs/guide/ui/values.md", "# 値\n\n## 並び\n"));
        var documents = Classify("docs/source.md", "docs/reference/ui/problems.md", "docs/reference/ui/values.md", "docs/guide/ui/values.md");

        var findings = DocumentReferenceRule.Find(tree, documents);

        Assert.Equal(["docs/source.md:4", "docs/source.md:5", "docs/source.md:6"], findings.Select(finding => finding.Location));
        Assert.Contains("does not have that heading", findings[0].Reason);
        Assert.Contains("Write a longer path", findings[1].Reason);
        Assert.Contains("No document has that path", findings[2].Reason);
    }

    [Fact]
    public void DocumentSet_ShouldClassifyMarkdownByTheGivenRule_AndAsCurrentWithoutOne()
    {
        string[] files = ["docs/tasks/done/a.md", "docs/architecture.md", "src/a.cs"];

        Assert.Equal(
        [
            new DocumentEntry("docs/architecture.md", DocumentKind.Current),
            new DocumentEntry("docs/tasks/done/a.md", DocumentKind.Record),
        ], Classify(files));
        Assert.All(DocumentSet.Classify(files), document => Assert.Equal(DocumentKind.Current, document.Kind));
    }

    [Fact]
    public void BacklogRule_ShouldCheckShapeVocabularyAndReferences()
    {
        var list = string.Join('\n',
            string.Join('\t', DocumentPolicy.Backlog.Columns),
            "B001\tWaitPoint\t機能\t題\t概要\t未着手",
            "B002\t開発プロセス\t道具\t題\t概要\t起票済み",
            "B002\t開発プロセス\t機能\t\t概要\t終わった",
            "B3\t未知の領域\t機能\t題\t概要\t見送り",
            "B004\t短い行") + "\n";
        var tree = Tree(
            ("docs/ja/development/backlog.tsv", list),
            ("docs/ja/architecture.md", "[B001](backlog.tsv) と [B009](backlog.tsv) と `[B010](backlog.tsv)`\n"
                + "[B010](../other/another.tsv) は別の表\n"));
        var documents = Classify("docs/ja/architecture.md");

        var findings = BacklogRule.Find(tree, documents, DocumentPolicy.Backlog, out var rows);

        Assert.Equal(4, rows);
        Assert.Equal(
        [
            "docs/ja/development/backlog.tsv:4",
            "docs/ja/development/backlog.tsv:4",
            "docs/ja/development/backlog.tsv:4",
            "docs/ja/development/backlog.tsv:4",
            "docs/ja/development/backlog.tsv:5",
            "docs/ja/development/backlog.tsv:5",
            "docs/ja/development/backlog.tsv:6",
            "docs/ja/architecture.md:1",
        ], findings.Select(finding => finding.Location));
        Assert.Contains("B009", findings[^1].Reason);
    }

    [Fact]
    public void CodeNameRule_ShouldFindMissingNamesPathsAndCommands_ButNotExamplesPlaceholdersOrGenerated()
    {
        const string Readme = """
            # 道具

            - `TraceHitRecord` と `RenamedAway` と `XxxConverter` と `HTML`
            - `src/Observation/Hit.cs` と `Observation/Hit.cs` と `Hit/Missing.cs` と `Observation/Hit` と `src/Gone/`
            - `.rtd/session/` と `<module>/Support/` と `docs/audits/YYYY-MM-DD/a.md` と `/api/runs` と `text/plain` と `session/` と `module/機能` と `.git/config`

            ```bash
            dotnet dev.cs test --unit
            dotnet dev.cs vanished
            ```
            """;
        var tree = Tree(("README.md", Readme), ("src/Observation/Hit.cs", "class TraceHitRecord {}"));
        var documents = Classify("README.md", "docs/tasks/done/old.md");
        var inventory = new CodeInventory(
            CodeNameRule.CollectWords(["class TraceHitRecord {}"]),
            ["src/Observation/Hit.cs", "README.md"],
            // As with check-ignore of git, a line that matches only folders (.rtd/session/) matches a folder not on disk only when asked as a file inside it
            paths => paths.Where(path => path.StartsWith(".rtd/", StringComparison.Ordinal) && path.EndsWith(CodeNameRule.ChildProbe, StringComparison.Ordinal)).ToHashSet(),
            new HashSet<string> { "test", "help" });

        var findings = CodeNameRule.Find(tree, documents, inventory);

        Assert.Equal(
        [
            ("README.md", 3, "RenamedAway"),
            ("README.md", 4, "Hit/Missing.cs"),
            ("README.md", 4, "src/Gone"),
            ("README.md", 9, "dotnet dev.cs vanished"),
        ], findings.Select(finding => (finding.Document, finding.Line, finding.Term)).OrderBy(item => item.Line).ThenBy(item => item.Term, StringComparer.Ordinal));
    }

    [Fact]
    public void HeadingUniquenessRule_ShouldCheckWithinDocumentEverywhere_AndAcrossDocumentsOnlyUnderShared()
    {
        var tree = Tree(
            ("docs/a.md", "# A\n\n## 方針\n\n## 概要\n\n### 概要\n"),
            ("docs/b.md", "# B\n\n## 方針\n"),
            ("dev/tools/X/README.md", "# X\n\n## 書き方\n"),
            ("dev/tools/Y/README.md", "# Y\n\n## 書き方\n\n```\n# 概要\n```\n"));
        var documents = Classify("docs/a.md", "docs/b.md", "dev/tools/X/README.md", "dev/tools/Y/README.md");

        var findings = HeadingUniquenessRule.Find(tree, documents, "docs");

        Assert.Equal(
        [
            ("docs/a.md", 3, "方針"),
            ("docs/a.md", 5, "概要"),
            ("docs/a.md", 7, "概要"),
            ("docs/b.md", 3, "方針"),
        ], findings.Select(finding => (finding.Document, finding.Line, finding.Term)));
    }

    [Fact]
    public void ForbiddenFormRule_ShouldFindLineNumbersPathsDatesAndWording_OutsideCodeAndLinkText()
    {
        const string Text = """
            # 決まり

            Foo.cs:12 を直す。ポートは localhost:5100 と 127.0.0.1:5000。
            置き場は D:\data\x と `D:/data/y`。WSL では /mnt/d/rtd/ を使わない。URL は http://example.com/。
            2026-09-26 に決めた。経緯は [2026-10-01 の記録](log.md)。`2026-11-11` はコード。
            RTD のデバッガーは、環境変数 RTD_TOKEN_DIR と診断 RTD1801 と印 [RTD] と `RTD` を読む。
            """;
        var tree = Tree(("docs/rule.md", Text), ("docs/measured.md", "2026-09-26 に測った\n"), ("tools/README.md", "RTD のデバッガー\n"));
        var documents = Classify("docs/rule.md", "docs/measured.md", "tools/README.md");

        var findings = ForbiddenFormRule.Find(tree, documents, ["docs/measured.md"], ["docs/"]);

        Assert.Equal(
        [
            (3, "Foo.cs:12"),
            (4, @"D:\data\x"),
            (4, "D:/data/y"),
            (4, "/mnt/d/rtd/"),
            (5, "2026-09-26"),
            (6, "RTD"),
            (6, "デバッガー"),
        ], findings.Where(finding => finding.Document == "docs/rule.md").Select(finding => (finding.Line, finding.Term)));
        Assert.DoesNotContain(findings, finding => finding.Document == "docs/measured.md");
        Assert.DoesNotContain(findings, finding => finding.Document == "tools/README.md");
    }

    [Fact]
    public void PlainWordingRule_ShouldFindCoinedWordsAndEnglishCommonNouns_OnlyInCheckedDocumentsOutsideCode()
    {
        const string Text = """
            # 決まり

            UI の口は持ち主だけを通し、ほかは断る。判断の矢印と時間帯と入口は普通の語。
            記録が無い project は `project` と `--accept-remote-debuggees` と Projects/project.json を読まない。
            """;
        var tree = Tree(("docs/rewritten.md", Text), ("docs/old.md", "UI の口\n"));
        var documents = Classify("docs/rewritten.md", "docs/old.md");

        var findings = PlainWordingRule.Find(tree, documents, ["docs/rewritten.md"]);

        Assert.Equal(
        [
            (3, "口"),
            (3, "持ち主"),
            (3, "断る"),
            (4, "無い"),
            (4, "project"),
        ], findings.OrderBy(finding => finding.Line).ThenBy(finding => Text.Split('\n')[finding.Line - 1].IndexOf(finding.Term, StringComparison.Ordinal))
            .Select(finding => (finding.Line, finding.Term)));
        Assert.DoesNotContain(findings, finding => finding.Document == "docs/old.md");
    }

    [Fact]
    public void CommentReferenceRule_ShouldResolveByUniqueNameOrPath_AndCheckHeadings()
    {
        const string Code = """
            // 理由は architecture.md「観測事実の保持と取り出し > 窓の外の値」と ui-design.md「`data-*` の語彙」
            // 消えた節: architecture.md「無い見出し」・名前が 2 つ: README.md「Access Token」・パスなら .rtd/README.md「Access Token」
            var text = "gone.md「何か」";
            """;
        var tree = Tree(
            ("src/Sample/Sample.cs", Code),
            ("docs/architecture.md", Architecture),
            ("docs/ui-design.md", "# UI\n\n### `data-*` の語彙\n"),
            (".rtd/README.md", "# RTD\n\n## Access Token\n"),
            ("README.md", "# 製品\n"));
        var documents = Classify("docs/architecture.md", "docs/ui-design.md", ".rtd/README.md", "README.md");

        var findings = CommentReferenceRule.Find(tree, documents, ["src/Sample/Sample.cs"]);

        Assert.Equal(["src/Sample/Sample.cs:2", "src/Sample/Sample.cs:2", "src/Sample/Sample.cs:3"], findings.Select(finding => finding.Location));
        Assert.Contains("does not have that heading", findings[0].Reason);
        Assert.Contains("Write the path", findings[1].Reason);
        Assert.Contains("No document has that name", findings[2].Reason);
    }

    [Fact]
    public void RuleCatalogDocumentedRule_ShouldReportBothDirections_InCurrentDocumentsOnly()
    {
        var tree = Tree(
            ("docs/rule.md", "- async void は書かない（`Arch.Concurrency.NoAsyncVoid`）\n- 消えた rule（`Arch.Gone.Rule`）\n"),
            ("docs/tasks/done/old.md", "`Arch.Docs.Missing` と `Arch.Old.Rule`\n"));
        var documents = Classify("docs/rule.md", "docs/tasks/done/old.md");

        var findings = RuleCatalogDocumentedRule.Find(tree, documents, ["Arch.Concurrency.NoAsyncVoid", "Arch.Docs.Missing"]);

        Assert.Equal(["docs/rule.md:2", "Arch.Docs.Missing"], findings.Select(finding => finding.Location));
    }

    [Fact]
    public void DocumentExceptions_ShouldSkipListedViolations_AndReportUnusedOrUnexplainedEntries()
    {
        DocumentViolation[] violations =
        [
            new("docs/a.md", 3, "PrintWindow", "missing"),
            new("docs/a.md", 9, "Renamed", "missing"),
        ];
        DocumentException[] exceptions =
        [
            new("docs/a.md", "PrintWindow", "Windows API"),
            new("docs/a.md", "Fixed", "row left after the fix"),
            new("docs/b.md", "Example", " "),
        ];

        var findings = DocumentExceptions.Apply(violations, exceptions);

        Assert.Equal(["docs/a.md:9", "docs/a.md", "docs/b.md", "docs/b.md"], findings.Select(finding => finding.Location));
        Assert.Contains("matches nothing", findings[1].Reason);
        Assert.Contains("has no reason", findings[3].Reason);
    }

    [Fact]
    public void DocumentSizeRule_ShouldCountLinesOutsideCodeAndTables_AndRatchetAllowances()
    {
        var limits = new DocumentSizeLimits(Lines: 4, LineChars: 10, CellChars: 5);
        var tree = Tree(
            ("docs/a.md", "# A\n\n12345678901\n```\n12345678901234\n```\n| 123456 | 1 |\n[短い](とても長いリンクの指し先.md)\n"),
            ("docs/b.md", "# B\n\n12345678901\n12345678901\n"),
            ("docs/c.md", "# C\n"));
        var documents = Classify("docs/a.md", "docs/b.md", "docs/c.md");
        DocumentSizeAllowance[] allowances =
        [
            new("docs/b.md", DocumentSizeMeasure.LongLines, 3, "decreased"),
            new("docs/c.md", DocumentSizeMeasure.Lines, 9, "within the limit"),
        ];

        var findings = DocumentSizeRule.Find(tree, documents, _ => limits, allowances);

        Assert.Equal(["docs/a.md", "docs/a.md", "docs/a.md", "docs/b.md", "docs/c.md"], findings.Select(finding => finding.Location));
        Assert.Contains("8 lines", findings[0].Reason);
        Assert.Contains("1 (line 3)", findings[1].Reason);
        Assert.Contains("1 (line 7)", findings[2].Reason);
        Assert.Contains("from 3 to 2", findings[3].Reason);
        Assert.Contains("now within the limit", findings[4].Reason);
    }

    [Fact]
    public void IndexCoverageRule_ShouldAcceptFileAndFolderLinks()
    {
        var tree = Tree(
            ("AGENTS.md", "| a | [a](docs/ja/a.md) |\n| design | [design/](docs/ja/design/) |\n"),
            ("docs/ja/a.md", "# A\n"), ("docs/ja/design/x.md", "# X\n"), ("docs/ja/b.md", "# B\n"), ("docs/dev/c.md", "# C\n"));
        var documents = Classify("AGENTS.md", "docs/ja/a.md", "docs/ja/design/x.md", "docs/ja/b.md", "docs/dev/c.md");

        var findings = IndexCoverageRule.Find(tree, documents, "AGENTS.md", ["docs/ja", "docs/dev"]);

        Assert.Equal(["docs/dev/c.md", "docs/ja/b.md"], findings.Select(finding => finding.Location).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TranslationListRule_ShouldFindUnlistedDocumentsStrayTranslationsAndWrongMarks_ButNotOldHashes()
    {
        static string Marked(string original) => $"<!-- translation-of: {original} @ {new string('0', 40)} -->\n\n# Title\n";
        var tree = Tree(
            ("docs/en/README.md", "[README](../../README.md) [a](guide/a.md#start) [ja](../ja/guide/a.md) [b](guide/b.md) [ja](../ja/guide/b.md) [c](../ja/c.md) `[d](../ja/d.md)` [ja](../ja/)\n"),
            ("README.md", "# Product\n"), ("README.ja.md", "# 製品\n"),
            ("docs/en/guide/a.md", "\uFEFF" + Marked("docs/ja/guide/a.md")), ("docs/ja/guide/a.md", "# A\n"),
            ("docs/en/guide/b.md", Marked("docs/ja/guide/a.md")), ("docs/ja/guide/b.md", "# B\n"),
            ("docs/en/c.md", Marked("docs/ja/c.md")), ("docs/ja/c.md", "# C\n"),
            ("docs/ja/d.md", "# D\n"),
            ("docs/en/stray.md", Marked("docs/ja/stray.md")),
            ("docs/guide/f.md", Marked("docs/ja/guide/a.md")),
            ("dev/docs/e.md", "# E\n"));
        var documents = Classify("docs/en/README.md", "README.md", "README.ja.md", "docs/en/guide/a.md", "docs/ja/guide/a.md", "docs/en/guide/b.md", "docs/ja/guide/b.md",
            "docs/en/c.md", "docs/ja/c.md", "docs/ja/d.md", "docs/en/stray.md", "docs/guide/f.md", "dev/docs/e.md");

        var findings = TranslationListRule.Find(tree, documents, DocumentPolicy.TranslationConvention);

        Assert.Equal(["README.md", "docs/en/c.md", "docs/en/guide/b.md", "docs/en/stray.md", "docs/guide/f.md", "docs/ja/d.md"], findings.Select(finding => finding.Location));
        Assert.Contains("first line is not a mark", findings[0].Reason);
        Assert.Contains("not linked", findings[1].Reason);
        Assert.Contains("names docs/ja/guide/a.md", findings[2].Reason);
        Assert.Contains("no original at docs/ja/stray.md", findings[3].Reason);
        Assert.Contains("neither among the originals nor among the translations", findings[4].Reason);
        Assert.Contains("not linked", findings[5].Reason);
    }

    [Fact]
    public void AuthorityDirectionRule_ShouldFindMutualAuthority_ButNotOneWayOrCorrectness()
    {
        var tree = Tree(
            ("docs/a.md", "用語は [b](b.md) が正。\n"),
            ("docs/b.md", "形の規則は [a](a.md) が権威。\n"),
            ("docs/c.md", "[a](a.md) の書き方が正しい。正は [d](d.md)。\n"),
            ("docs/d.md", "# D\n"));
        var documents = Classify("docs/a.md", "docs/b.md", "docs/c.md", "docs/d.md");

        var findings = AuthorityDirectionRule.Find(tree, documents);

        Assert.Equal([("docs/a.md", "docs/b.md")], findings.Select(finding => (finding.Document, finding.Term)));
    }

    [Fact]
    public void DuplicateSentenceRule_ShouldFindTheSameLongSentenceAcrossDocuments_ButNotReferencesOrShortOnes()
    {
        const string Long = "取りこぼした範囲は黙らずに記録に残し、読み手が読む記録にその範囲と理由と件数を書く";
        var tree = Tree(
            ("docs/a.md", $"- {Long}。短い文。\n詳しくは [x.md](x.md)「とても長い見出しの名前で四十字を軽く超えるもの」を見る。\n"),
            ("docs/b.md", $"**{Long}**。短い文。\n詳しくは [x.md](../x.md)「とても長い見出しの名前で四十字を軽く超えるもの」を見る。\n"),
            ("docs/c.md", $"{Long}\n"));
        var documents = Classify("docs/a.md", "docs/b.md", "docs/c.md");

        var findings = DuplicateSentenceRule.Find(tree, documents);

        Assert.Equal(["docs/a.md", "docs/b.md", "docs/c.md"], findings.Select(finding => finding.Document));
        Assert.All(findings, finding => Assert.Equal(DuplicateSentenceRule.Term(DuplicateSentenceRule.Normalize(Long)), finding.Term));
    }

    [Fact]
    public void UnimplementedMarkRule_ShouldRequireAnExistingBacklogId()
    {
        var tree = Tree(("docs/a.md", "- 検索（未実装: [B200](backlog.tsv)）\n- 範囲（未実装: B999）\n- まだ未実装\n- `未実装` は例\n"));
        var documents = Classify("docs/a.md");

        var findings = UnimplementedMarkRule.Find(tree, documents, new HashSet<string>(["B200"], StringComparer.Ordinal));

        Assert.Equal([(2, "B999"), (3, "未実装")], findings.Select(finding => (finding.Line, finding.Term)));
    }

    [Fact]
    public void SpecPromiseRule_ShouldMatchPromisesAndTestTraitsBothWays()
    {
        var tree = Tree(
            ("docs/spec/a.md", "- 取りこぼしは黙らない（`Spec.Recording.NoSilentLoss`）\n- 止める前に取る（`Spec.WaitPoint.CaptureBeforeWait`）\n"),
            ("tests/A.cs", "[Fact]\n[Trait(\"Spec\", \"Spec.Recording.NoSilentLoss\")]\npublic void A() { }\n"),
            ("tests/B.cs", "[Trait(\"Spec\", \"Spec.Gone.Promise\")]\npublic void B() { }\n"));
        var documents = Classify("docs/spec/a.md");

        var findings = SpecPromiseRule.Find(tree, documents, ["tests/A.cs", "tests/B.cs"]);

        Assert.Equal(["docs/spec/a.md", "tests/B.cs"], findings.Select(finding => finding.Location));
        Assert.Contains("Spec.WaitPoint.CaptureBeforeWait", findings[0].Reason);
        Assert.Contains("Spec.Gone.Promise", findings[1].Reason);
    }

    [Fact]
    public void ShippedGuideRule_ShouldFindReferencesThatLeaveTheFolder_ButNotWebLinksCodeOrNeighbors()
    {
        const string Skill = """
            # Skill

            - [notes](notes.md) and notes.md「Notes」 and [web](https://example.com) and `src/Observation/` and `docs/ja/x.md「見出し」`
            - [observation](../docs/ja/observation.md)
            - observation.md「Inspect」
            - [missing](missing.md)

            ```
            [in code](../docs/ja/observation.md)
            ```
            """;
        var tree = Tree(
            (".rtd/SKILL.md", Skill),
            (".rtd/notes.md", "# Notes\n"),
            ("docs/ja/observation.md", "# Observation\n\n## Inspect\n"));

        var findings = ShippedGuideRule.Find(tree, ".rtd/SKILL.md");

        Assert.Equal([".rtd/SKILL.md:4", ".rtd/SKILL.md:6", ".rtd/SKILL.md:5"], findings.Select(finding => finding.Location));
    }

    private static DocumentTree Tree(params (string Path, string Text)[] files) =>
        DocumentTree.InMemory(files.ToDictionary(file => file.Path, file => file.Text, StringComparer.Ordinal));

    private static IReadOnlyList<DocumentEntry> Classify(params string[] paths) =>
        DocumentSet.Classify(paths, path => path.StartsWith("docs/tasks/done/", StringComparison.Ordinal) ? DocumentKind.Record : DocumentKind.Current);
}
