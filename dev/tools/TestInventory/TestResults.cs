using System.Xml.Linq;

namespace RealtimeDebugger.Dev.TestInventory;

/// <summary>One test method's worth of the xUnit results (`-xml`). The cases of a `[Theory]` are combined into one.</summary>
internal sealed record TestMethodResult(
    string Project,
    string TypeName,
    string MethodName,
    string SourceFile,
    int SourceLine,
    int Cases,
    double Seconds,
    bool Explicit,
    bool IntegrationTrait);

internal static class TestResults
{
    /// <summary>Reads the `*.xml` files directly under the folder (one run of `dotnet dev.cs test`). The project name is the file name.</summary>
    internal static IReadOnlyList<TestMethodResult> Read(string resultsDirectory)
    {
        var methods = new List<TestMethodResult>();
        foreach (var file in Directory.EnumerateFiles(resultsDirectory, "*.xml").Order(StringComparer.Ordinal))
        {
            var project = Path.GetFileNameWithoutExtension(file);
            var tests = XDocument.Load(file).Descendants("test");
            methods.AddRange(
                tests
                    .GroupBy(test => ((string)test.Attribute("type")!, (string)test.Attribute("method")!))
                    .Select(cases =>
                    {
                        var first = cases.First();
                        return new TestMethodResult(
                            project,
                            cases.Key.Item1,
                            cases.Key.Item2,
                            (string?)first.Attribute("source-file") ?? "",
                            (int?)first.Attribute("source-line") ?? 0,
                            cases.Count(),
                            cases.Sum(test => (double?)test.Attribute("time") ?? 0),
                            // Explicit tests do not run and are listed as NotRun (there is no other reason for not running).
                            cases.All(test => (string?)test.Attribute("result") == "NotRun"),
                            first.Descendants("trait").Any(trait =>
                                (string?)trait.Attribute("name") == "Category" && (string?)trait.Attribute("value") == "Integration"));
                    }));
        }

        return methods;
    }

    /// <summary>Date and time of the results (the update time of the newest xml). For the reader to see whether old results are being counted.</summary>
    internal static DateTime ResultTime(string resultsDirectory) =>
        Directory.EnumerateFiles(resultsDirectory, "*.xml").Max(File.GetLastWriteTime);
}
