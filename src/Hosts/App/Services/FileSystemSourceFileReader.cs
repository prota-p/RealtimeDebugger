using Microsoft.Extensions.Logging;
using RealtimeDebugger.UI.Public;

namespace RealtimeDebugger.Hosts.App.Services;

/// <summary>Reads source from the local file system. The host's implementation of an environment-dependent interface on the RCL side.</summary>
/// <remarks>The PC where the debugger runs does the reading. The device that opens the UI (a smartphone etc.) does not read the source and only receives the drawn result.</remarks>
internal sealed class FileSystemSourceFileReader(ILogger<FileSystemSourceFileReader> logger) : ISourceFileReader
{
    public SourceFileRead Read(string absolutePath)
    {
        if (string.IsNullOrEmpty(absolutePath) || !File.Exists(absolutePath))
        {
            return SourceFileRead.NotFound;
        }

        try
        {
            return SourceFileRead.Of(File.ReadAllLines(absolutePath));
        }
        catch (FileNotFoundException)
        {
            // Disappeared after the check.
            return SourceFileRead.NotFound;
        }
        catch (DirectoryNotFoundException)
        {
            return SourceFileRead.NotFound;
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Failed to read source file: {Path}", absolutePath);
            return SourceFileRead.Unreadable;
        }
        catch (UnauthorizedAccessException ex)
        {
            logger.LogWarning(ex, "Failed to read source file: {Path}", absolutePath);
            return SourceFileRead.Unreadable;
        }
    }
}
