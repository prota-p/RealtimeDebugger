namespace RealtimeDebugger.Tests.Unit.Support;

/// <summary>
/// Comparison with an expected file (a file that pins output in a human-readable form).
/// Line breaks on both sides are normalized to <c>\n</c> before comparing. If they differ, writes <c>*.actual.*</c> next to the expected file and fails; if they match, deletes it.
/// </summary>
internal static class ExpectedFile
{
    /// <summary>Builds the absolute path of an expected file relative to <c>tests/Unit/</c> (points to the source side, not the build output).</summary>
    public static string PathOf(params string[] segmentsUnderUnit)
        => Path.Combine([RepositoryRoot(), "tests", "Unit", .. segmentsUnderUnit]);

    /// <summary>Reads an expected file with its line breaks normalized (for when it is used as input, such as request JSON).</summary>
    public static string Read(string expectedPath)
        => Normalize(File.ReadAllText(expectedPath));

    /// <summary>Compares output with the expected file. When there is no expected file, it also writes <c>*.actual.*</c> and fails (the first generation).</summary>
    public static void AssertMatches(string expectedPath, string actual)
    {
        var normalizedActual = Normalize(actual);
        var actualPath = ActualPathOf(expectedPath);
        var expected = File.Exists(expectedPath) ? Read(expectedPath) : null;
        if (expected == normalizedActual)
        {
            if (File.Exists(actualPath))
            {
                File.Delete(actualPath);
            }

            return;
        }

        File.WriteAllText(actualPath, normalizedActual);
        Assert.Fail(expected == null
            ? $"期待値ファイルが無い。出力を書いた: {actualPath}（内容を確かめて {Path.GetFileName(expectedPath)} へ写す）"
            : $"{Path.GetFileName(expectedPath)} が期待値と違う。差分: {expectedPath} ↔ {actualPath}");
    }

    /// <summary><c>x.plan.txt</c> → <c>x.plan.actual.txt</c> (keeps the extension so that diff tools can open it).</summary>
    private static string ActualPathOf(string expectedPath)
        => Path.ChangeExtension(expectedPath, ".actual" + Path.GetExtension(expectedPath));

    private static string Normalize(string text) => text.Replace("\r\n", "\n");

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "RealtimeDebugger.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
