using RealtimeDebugger.Tests.Fixtures.Transformation;
using System.Text;
using RealtimeDebugger.Transformation.Domain.Models.Planning;

namespace RealtimeDebugger.Tests.Unit.Transformation.Support;

/// <summary>
/// Renders a plan as human-readable text (the format of the expected-value files). One statement = a heading line (id, span, source excerpt, method, and the number of sites for a shared statement) + a line of variables.
/// The static type table (numbers and type names) is at the end. Expected values are read as the specification: which points become statements, what is visible at each statement, and which types get numbers.
/// </summary>
internal static class PlanText
{
    public static string Render(InstrumentationPlan plan, CompiledCorpus corpus)
    {
        var text = new StringBuilder();
        foreach (var statement in plan.Statements)
        {
            var document = plan.Documents[statement.DocumentIndex];
            var relative = Path.GetRelativePath(corpus.ProjectDirectory, document.AbsolutePath);
            var method = statement.MethodIndex >= 0 ? document.Methods[statement.MethodIndex] : null;
            var entry = method?.EntryStatementId == statement.StatementId ? " (entry)" : "";
            var span = statement.Span;
            text.Append($"#{statement.StatementId} {relative} {span.StartLine}:{span.StartColumn}-{span.EndLine}:{span.EndColumn}");
            text.Append($"  {Excerpt(corpus.Sources[relative], span.StartLine, span.StartColumn, span.EndLine, span.EndColumn)}");
            var sites = statement.Sites.Count > 1 ? $" [sites: {statement.Sites.Count}]" : "";
            text.AppendLine($"  <{method?.MethodName ?? "no method"}>{entry}{sites}");
            if (statement.Locals.Count > 0)
            {
                text.AppendLine($"    {string.Join("; ", statement.Locals.Select(variable => $"{variable.Name}: {variable.StaticTypeName ?? "?"}"))}");
            }
        }

        text.AppendLine("static types:");
        for (var id = 0; id < plan.StaticTypes.Names.Count; id++)
        {
            text.AppendLine($"  #{id} {plan.StaticTypes.Names[id]}");
        }

        return text.ToString().Replace("\r\n", "\n");
    }

    /// <summary>The source of the span (only the first line + "…" for multiple lines; cut if long).</summary>
    private static string Excerpt(string source, int startLine, int startColumn, int endLine, int endColumn)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        var line = lines[startLine - 1];
        var end = startLine == endLine ? Math.Min(endColumn - 1, line.Length) : line.Length;
        var excerpt = line[Math.Min(startColumn - 1, line.Length)..end];
        if (startLine != endLine)
        {
            excerpt += "…";
        }

        return excerpt.Length > 60 ? excerpt[..60] + "…" : excerpt;
    }
}
