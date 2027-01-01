using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Host;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Text;
using RealtimeDebugger.Dev.RefactorCli.Commands;
using System.Reflection;

namespace RealtimeDebugger.Dev.RefactorCli;

/// <summary>Gathers the processing common to all commands: creating the MSBuildWorkspace, opening the solution, and reporting and applying the changes.</summary>
internal sealed class RefactorSession : IDisposable
{
    /// <summary>Limit on the number of new errors listed by --verify.</summary>
    private const int MaxReportedErrors = 20;

    private readonly MSBuildWorkspace _workspace;

    private RefactorSession(MSBuildWorkspace workspace, Solution solution)
    {
        _workspace = workspace;
        Solution = solution;
    }

    /// <summary>The solution before the transformation. Commands take this as input and build a new Solution.</summary>
    public Solution Solution { get; }

    public static async Task<RefactorSession> OpenAsync(string solutionPath)
    {
        var workspace = MSBuildWorkspace.Create(new Dictionary<string, string>(), CreateHostServices());
        workspace.RegisterWorkspaceFailedHandler(e =>
        {
            // Continue with a warning for things that cannot be resolved, such as Razor-generated types (known for the debuggee Blazor projects, etc.)
            var prefix = e.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure ? "error" : "warn";
            Console.Error.WriteLine($"[{prefix}] {e.Diagnostic.Message}");
        });

        Console.WriteLine($"Loading: {solutionPath}");
        var solution = solutionPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            ? (await workspace.OpenProjectAsync(solutionPath)).Solution
            : await workspace.OpenSolutionAsync(solutionPath);

        return new RefactorSession(workspace, solution);
    }

    /// <summary>Creates a MEF composition that adds the Features assemblies to the default composition of MSBuildWorkspace.</summary>
    /// <remarks>
    /// The default composition contains only the services of the Workspaces layer, and the namespace sync that the move command uses
    /// (IChangeNamespaceService) is in the Features layer, so it cannot be resolved at run time unless it is composed explicitly.
    /// </remarks>
    private static HostServices CreateHostServices()
    {
        var assemblies = MSBuildMefHostServices.DefaultAssemblies
            .Add(Assembly.Load("Microsoft.CodeAnalysis.Features"))
            .Add(Assembly.Load("Microsoft.CodeAnalysis.CSharp.Features"));

        return MefHostServices.Create(assemblies);
    }

    /// <summary>Reports the changes and applies them unless it is a dry run. Returns the exit code of the process.</summary>
    public async Task<int> ReportAndApplyAsync(CommandResult result, CommonOptions options)
    {
        var newSolution = result.NewSolution
            ?? throw new ArgumentException("A failed result cannot be applied.", nameof(result));

        var changedDocuments = await ReportChangesAsync(newSolution, options.ShowDiff);

        if (result.PendingMove is { } pendingMove)
        {
            Console.WriteLine($"  (file move) {Relative(pendingMove.FromPath)} → {Relative(pendingMove.ToPath)}");
        }

        if (changedDocuments == 0 && result.PendingMove == null)
        {
            Console.WriteLine("No changes.");
            return 0;
        }

        if (options.Verify && !await VerifyAsync(newSolution, options))
        {
            return 4;
        }

        if (options.DryRun)
        {
            Console.WriteLine($"[dry-run] {changedDocuments} file(s) would change. Nothing applied.");
            return 0;
        }

        if (changedDocuments > 0 && !_workspace.TryApplyChanges(newSolution))
        {
            Console.Error.WriteLine("Failed to apply changes to the workspace.");
            return 3;
        }

        Console.WriteLine($"Applied: {changedDocuments} file(s) changed.");

        if (result.PendingMove is { } move)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(move.ToPath)!);
            File.Move(move.FromPath, move.ToPath);
            Console.WriteLine($"Moved: {Relative(move.FromPath)} → {Relative(move.ToPath)}");
        }

        return 0;
    }

    /// <summary>Compares the compilation errors before and after applying, and returns true if there are no new errors.</summary>
    /// <remarks>
    /// The comparison key is (project name, diagnostic ID, message) and does not include the position,
    /// so that line shifts caused by a rename are not falsely detected as new errors.
    /// It compiles all projects twice, so it is slow. It runs by default, and --no-verify turns it off.
    /// </remarks>
    private async Task<bool> VerifyAsync(Solution newSolution, CommonOptions options)
    {
        Console.WriteLine("Verify: comparing the compilation errors before and after the change...");

        var baseline = await CollectErrorsAsync(Solution);
        if (baseline.Count > 0 && !options.AllowBaselineErrors)
        {
            ReportBaselineErrors(baseline);
            return false;
        }

        var current = await CollectErrorsAsync(newSolution);
        var introduced = current.Except(baseline).ToArray();

        if (introduced.Length == 0)
        {
            Console.WriteLine(baseline.Count == 0
                ? "Verify: no new compilation errors."
                : $"Verify: no new compilation errors ({baseline.Count} existing error(s) allowed).");
            return true;
        }

        Console.Error.WriteLine($"Verify: this change introduces {introduced.Length} new compilation error(s). Nothing applied.");
        foreach (var error in introduced.Take(MaxReportedErrors))
        {
            Console.Error.WriteLine($"  {error}");
        }

        if (introduced.Length > MaxReportedErrors)
        {
            Console.Error.WriteLine($"  ...and {introduced.Length - MaxReportedErrors} more");
        }

        return false;
    }

    /// <summary>
    /// Reports the errors that already exist before applying, and stops. The cause is one of two, and both should be fixed first.
    /// If the source is broken, semantic refactoring has no foundation; if the workspace is degraded,
    /// verify is a mere decoration that keeps saying "no new errors" (actual example: the Razor source generator was
    /// not loaded, and not a single UI type was resolved).
    /// </summary>
    private static void ReportBaselineErrors(IReadOnlyCollection<string> baseline)
    {
        Console.Error.WriteLine(
            $"Verify: {baseline.Count} compilation error(s) exist before the change. Nothing applied. " +
            "Either the source is broken or the semantic analysis of the workspace is degraded " +
            "(how to fix: dev/tools/RefactorCli/README.md). " +
            "To proceed anyway, specify --allow-baseline-errors.");

        foreach (var error in baseline.Take(MaxReportedErrors))
        {
            Console.Error.WriteLine($"  (existing) {error}");
        }

        if (baseline.Count > MaxReportedErrors)
        {
            Console.Error.WriteLine($"  (existing) ...and {baseline.Count - MaxReportedErrors} more");
        }
    }

    private static async Task<HashSet<string>> CollectErrorsAsync(Solution solution)
    {
        var errors = new HashSet<string>(StringComparer.Ordinal);

        foreach (var project in solution.Projects)
        {
            var compilation = await project.GetCompilationAsync();
            if (compilation == null)
            {
                continue;
            }

            foreach (var diagnostic in compilation.GetDiagnostics())
            {
                if (diagnostic.Severity == DiagnosticSeverity.Error)
                {
                    errors.Add($"{project.Name}: {diagnostic.Id} {diagnostic.GetMessage()}");
                }
            }
        }

        return errors;
    }

    /// <summary>Outputs the documents that change, and returns the number of changed documents.</summary>
    private async Task<int> ReportChangesAsync(Solution newSolution, bool showDiff)
    {
        var changedCount = 0;
        var solutionChanges = newSolution.GetChanges(Solution);

        foreach (var projectChanges in solutionChanges.GetProjectChanges())
        {
            foreach (var documentId in projectChanges.GetChangedDocuments())
            {
                var oldDocument = Solution.GetDocument(documentId);
                var newDocument = newSolution.GetDocument(documentId);
                if (oldDocument == null || newDocument == null)
                {
                    continue;
                }

                var textChanges = (await newDocument.GetTextChangesAsync(oldDocument)).ToArray();
                var moved = !DocumentPath(oldDocument).Equals(DocumentPath(newDocument), StringComparison.Ordinal);
                if (textChanges.Length == 0 && !moved)
                {
                    continue;
                }

                changedCount++;
                var move = moved ? $" → {DocumentPath(newDocument)}" : string.Empty;
                Console.WriteLine($"  {Relative(oldDocument.FilePath)}{move} ({textChanges.Length} change(s))");

                if (showDiff)
                {
                    await PrintDiffAsync(oldDocument, newDocument, textChanges);
                }
            }
        }

        return changedCount;
    }

    /// <summary>Widens the changed parts to whole lines and shows them as a diff.</summary>
    /// <remarks>
    /// No context lines are added before or after (the changed lines themselves are listed with - / +). The purpose is to be able to judge the contents before applying,
    /// not to reproduce a complete unified diff.
    /// **Changes on the same line are combined into 1 hunk, and the + side is taken from the actual text of the changed document**.
    /// If each change were applied individually to the text before the change and drawn, then with multiple changes on the same line none of the + lines
    /// would be the final form (this actually gave a wrong display when 2 renames hit one line in rename-batch).
    /// </remarks>
    private static async Task PrintDiffAsync(Document oldDocument, Document newDocument, IReadOnlyList<TextChange> changes)
    {
        var oldText = await oldDocument.GetTextAsync();
        var newText = await newDocument.GetTextAsync();

        // Accumulated position shift caused by the preceding changes. TextChanges are in position order and do not overlap, so simple addition is enough
        var offset = 0;

        for (var i = 0; i < changes.Count;)
        {
            var startLine = oldText.Lines.GetLineFromPosition(changes[i].Span.Start);
            var endLineNumber = oldText.Lines.GetLineFromPosition(changes[i].Span.End).LineNumber;
            var hunkDelta = Delta(changes[i]);

            var next = i + 1;
            while (next < changes.Count &&
                   oldText.Lines.GetLineFromPosition(changes[next].Span.Start).LineNumber <= endLineNumber)
            {
                endLineNumber = Math.Max(endLineNumber, oldText.Lines.GetLineFromPosition(changes[next].Span.End).LineNumber);
                hunkDelta += Delta(changes[next]);
                next++;
            }

            var oldEnd = oldText.Lines[endLineNumber].End;
            var newStart = Math.Clamp(startLine.Start + offset, 0, newText.Length);
            var newEnd = Math.Clamp(oldEnd + offset + hunkDelta, newStart, newText.Length);

            Console.WriteLine($"    @@ line {startLine.LineNumber + 1} @@");
            PrintMarkedLines(oldText.ToString(TextSpan.FromBounds(startLine.Start, oldEnd)), '-');
            PrintMarkedLines(newText.ToString(TextSpan.FromBounds(newStart, newEnd)), '+');

            offset += hunkDelta;
            i = next;
        }

        static int Delta(TextChange change) => (change.NewText?.Length ?? 0) - change.Span.Length;
    }

    private static void PrintMarkedLines(string text, char marker)
    {
        foreach (var line in text.Split('\n'))
        {
            Console.WriteLine($"    {marker} {line.TrimEnd('\r')}");
        }
    }

    /// <summary>Logical location of a document (folders within the project + file name). Used to detect moves.</summary>
    private static string DocumentPath(Document document)
        => string.Join('/', document.Folders.Append(document.Name));

    private static string Relative(string? filePath)
        => filePath == null ? "<unknown>" : Path.GetRelativePath(Directory.GetCurrentDirectory(), filePath);

    public void Dispose() => _workspace.Dispose();
}
