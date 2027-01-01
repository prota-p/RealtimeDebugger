using RealtimeDebugger.Dev.TestInventory;

// Outputs the inventory list of the tests. For usage, see README.md.
var repositoryRoot = FindRepositoryRoot(Directory.GetCurrentDirectory());
if (repositoryRoot is null)
{
    Console.Error.WriteLine("Repository root (the folder with *.slnx) not found. Run this inside the repository.");
    return 2;
}

var resultsDirectory = Path.Combine(repositoryRoot, "artifacts", "test-logs");
var outputDirectory = Path.Combine(repositoryRoot, "artifacts", "test-inventory");
if (!Directory.Exists(resultsDirectory) || !Directory.EnumerateFiles(resultsDirectory, "*.xml").Any())
{
    Console.Error.WriteLine($"No xUnit results ({resultsDirectory}/*.xml). Run all the tests first: dotnet dev.cs test");
    return 1;
}

var results = TestResults.Read(resultsDirectory);
var reader = new AssertTargetReader();
var entries = results.Select(test => InventoryReport.Entry(repositoryRoot, test, reader.Read(test))).ToList();

Directory.CreateDirectory(outputDirectory);
var resultTime = TestResults.ResultTime(resultsDirectory);
InventoryReport.WriteSummary(Path.Combine(outputDirectory, "summary.md"), resultTime, entries);
InventoryReport.WriteTsv(Path.Combine(outputDirectory, "tests.tsv"), repositoryRoot, entries);

// Tests whose source could not be looked up (the results are old and the test was deleted or renamed) have empty assert targets.
var unread = entries.Count(entry => entry.Targets == AssertTargets.None);
Console.WriteLine($"results: {resultTime:yyyy-MM-dd HH:mm}");
Console.WriteLine($"tests: {entries.Count} methods, {entries.Sum(entry => entry.Test.Cases)} cases");
if (unread > 0)
{
    Console.WriteLine($"source not found: {unread} methods (results may be older than the source; rerun 'dotnet dev.cs test')");
}

Console.WriteLine($"output: {outputDirectory}");
return 0;

static string? FindRepositoryRoot(string start)
{
    for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
    {
        if (directory.EnumerateFiles("*.slnx").Any())
        {
            return directory.FullName;
        }
    }

    return null;
}
