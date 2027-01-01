using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Support;

/// <summary>Attaches an Analyzer to a source snippet and gets the diagnostics (for the Analyzer self-tests).</summary>
/// <remarks>
/// Requires that the snippet compiles, because a rule that resolves types silently passes a snippet that cannot be resolved.
/// The references are the BCL this test process can read (TRUSTED_PLATFORM_ASSEMBLIES), and for types outside the BCL (such as bUnit), a type with the same name is placed in the snippet.
/// </remarks>
internal static class AnalyzerRunner
{
    /// <summary>Assembly name treated as a test project (the Analyzer decides the scope of a rule from the assembly name. Placed under the name of this test assembly).</summary>
    public static readonly string TestAssemblyName = $"{typeof(AnalyzerRunner).Assembly.GetName().Name}.Snippet";

    public static readonly string ModuleAssemblyName = $"{nameof(RealtimeDebugger)}.Snippet";

    private const string ImplicitGlobalUsings = """
        global using global::System;
        global using global::System.Collections.Generic;
        global using global::System.Linq;
        global using global::System.Threading;
        global using global::System.Threading.Tasks;
        """;

    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);

    /// <summary>References of the snippet (the BCL this test process can read).</summary>
    public static IReadOnlyList<MetadataReference> References => LazyReferences.Value;

    private static readonly Lazy<IReadOnlyList<MetadataReference>> LazyReferences = new(() =>
        [.. ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(File.Exists)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))]);

    /// <summary>Compiles the snippet and returns the Analyzer diagnostics in order of position (those suppressed with <c>#pragma</c> are not included).</summary>
    /// <param name="path">Path of the snippet. Passed when trying a rule whose scope is decided by folder (such as <c>/Application/Conversion/</c>).</param>
    public static Task<IReadOnlyList<Diagnostic>> RunAsync(
        DiagnosticAnalyzer analyzer, string source, string? assemblyName = null, string path = "snippet.cs") =>
        RunAsync(analyzer, [(source, path)], assemblyName ?? TestAssemblyName);

    public static Task<IReadOnlyList<Diagnostic>> RunOnModuleAsync(DiagnosticAnalyzer analyzer, string source, string path = "snippet.cs") =>
        RunAsync(analyzer, [(source, path)], ModuleAssemblyName);

    /// <summary>Attaches to snippets of multiple files made into one Compilation (for rules whose scope is decided by which folders the module has).</summary>
    public static async Task<IReadOnlyList<Diagnostic>> RunAsync(
        DiagnosticAnalyzer analyzer, IReadOnlyList<(string Source, string Path)> sources, string assemblyName)
    {
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [
                .. sources.Select(source => CSharpSyntaxTree.ParseText(source.Source, ParseOptions, path: source.Path)),
                CSharpSyntaxTree.ParseText(ImplicitGlobalUsings, ParseOptions, path: "GlobalUsings.g.cs"),
            ],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var errors = compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                "The snippet does not compile (a rule that resolves types would silently pass it, so fix the snippet)\n  " +
                string.Join("\n  ", errors.Select(error => $"{error.Id} {error.Location.GetLineSpan()}: {error.GetMessage()}")));

        var diagnostics = await compilation.WithAnalyzers([analyzer]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return [.. diagnostics
            .OrderBy(diagnostic => diagnostic.Location.SourceTree?.FilePath, StringComparer.Ordinal)
            .ThenBy(diagnostic => diagnostic.Location.SourceSpan.Start)];
    }

    /// <summary>Reason in the message of a diagnostic (`{reason}: {requirement} ({permanent ID})`).</summary>
    public static string Reason(Diagnostic diagnostic)
    {
        var message = diagnostic.GetMessage();
        return message[..message.IndexOf($": {diagnostic.Descriptor.Title}", StringComparison.Ordinal)];
    }
}
