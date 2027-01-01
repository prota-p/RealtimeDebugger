using System.Diagnostics.CodeAnalysis;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Public;

/// <summary>Turns a relative path received from outside into an absolute path, only when it stays under the storage location (root).</summary>
/// <remarks>
/// <para>
/// Paths in debuggee registrations, Instrumentation Maps and Recordings are untrusted input; put into <c>Path.Combine</c> as is, they can
/// point outside the storage location (a path with a drive, <c>..</c>, UNC). Every place that builds a path, on both the reading and the writing side, must go through here.
/// </para>
/// <para>
/// The protection has 2 stages: the lexical contract (<see cref="RelativePathContract"/>), and a check that the normalized result is under root.
/// It does not touch the file system (it does not look at link targets. Not following links is the job of the reading side).
/// </para>
/// </remarks>
public static class ContainedPath
{
    /// <summary>Builds an absolute path under root. Returns false if <paramref name="relativePath"/> does not meet the contract or goes outside root.</summary>
    /// <param name="root">Absolute path of the storage location (a trusted value built by ourselves).</param>
    /// <param name="relativePath">Relative path received from outside (the separator may be either <c>/</c> or <c>\</c>).</param>
    public static bool TryCombine(string root, string? relativePath, [NotNullWhen(true)] out string? fullPath)
    {
        fullPath = null;
        if (string.IsNullOrEmpty(root) || !RelativePathContract.IsValid(relativePath))
        {
            return false;
        }

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var normalized = relativePath!.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var combined = Path.GetFullPath(Path.Combine(fullRoot, normalized));

        // The prefix comparison includes the separator (so that `C:\root2` is not read as being under `C:\root`).
        if (!combined.StartsWith(fullRoot + Path.DirectorySeparatorChar, PathComparison))
        {
            return false;
        }

        fullPath = combined;
        return true;
    }

    /// <summary>
    /// Whether an absolute path received from outside is a local path of this PC (fully qualified, and not a UNC or device path). Check before opening
    /// (with UNC, Windows goes to authenticate with the peer at the moment of trying to open it).
    /// </summary>
    public static bool IsLocalAbsolutePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        // `\\host\share`, `\\?\`, `\\.\`, and the same written with `/` (Win32 also reads `//host/share` as UNC).
        var isDoubleSeparator = path!.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1]);
        if (isDoubleSeparator)
        {
            return false;
        }

        foreach (var c in path)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSeparator(char c) => c == '/' || c == '\\';

    private static StringComparison PathComparison
        => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
