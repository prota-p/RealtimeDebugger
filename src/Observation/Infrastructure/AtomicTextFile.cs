namespace RealtimeDebugger.Observation.Infrastructure;

/// <summary>Atomic replacement of a text file. Writes to an adjacent `.tmp` and then renames, so that readers never see a partially written file.</summary>
internal static class AtomicTextFile
{
    public static async Task ReplaceAsync(string filePath, string content, CancellationToken cancellationToken)
    {
        EnsureDirectory(filePath);
        var tempPath = TempPathOf(filePath);
        await File.WriteAllTextAsync(tempPath, content, cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, filePath, overwrite: true);
    }

    public static void Replace(string filePath, string content)
    {
        EnsureDirectory(filePath);
        var tempPath = TempPathOf(filePath);
        File.WriteAllText(tempPath, content);
        File.Move(tempPath, filePath, overwrite: true);
    }

    private static string TempPathOf(string filePath) => filePath + ".tmp";

    private static void EnsureDirectory(string filePath)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }
}
