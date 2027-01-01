namespace RealtimeDebugger.DevCli;

/// <summary>Handling of output folders that are recreated.</summary>
internal static class Folders
{
    /// <summary>Deletes the folder along with its contents if it exists.</summary>
    public static void Delete(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
