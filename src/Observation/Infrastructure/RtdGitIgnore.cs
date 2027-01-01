using RealtimeDebugger.Observation.Application.ObservationConfiguration;

namespace RealtimeDebugger.Observation.Infrastructure;

/// <summary>Places, directly under `.rtd/`, a `.gitignore` that keeps all of its contents out of git.</summary>
/// <remarks>
/// Records (`session/`, `recordings/`) contain runtime values and screens of the debuggee, and may contain secrets (threat-model「ダンプの水準」). Even if the user configures nothing,
/// this keeps records from being added by `git add .`. Configuration (`config/`) and `SKILL.md` are treated the same, as personal local files, so that `.rtd/` produces no diff in the user's repository.
/// Users who want to share configuration rewrite this `.gitignore` themselves (an existing one is not rewritten).
/// </remarks>
internal static class RtdGitIgnore
{
    public const string FileName = ".gitignore";

    public const string Content = """
        # Written by RealtimeDebugger. This folder holds runtime values (including secrets), screenshots and personal observation settings: keep it out of git.
        # To share observation settings, replace this file with your own rules.
        *

        """;

    /// <summary>Creates a folder directly under `.rtd/` (`session/`, `recordings/`), and places a `.gitignore` in `.rtd/` if there is none.</summary>
    /// <remarks>For a folder whose parent is not `.rtd` (such as a temporary folder in tests), places it in that folder itself, so as not to hide the whole contents of an unknown folder.</remarks>
    public static void EnsureFor(string directory)
    {
        Directory.CreateDirectory(directory);
        var parent = Path.GetDirectoryName(Path.GetFullPath(directory));
        EnsureIn(parent != null && Path.GetFileName(parent) == ObservationConfigurationFileLayout.RtdDirectoryName ? parent : directory);
    }

    /// <summary>Creates the folder itself (`.rtd/`), and places a `.gitignore` in it if there is none.</summary>
    public static void EnsureIn(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, FileName);
        if (!File.Exists(path))
        {
            File.WriteAllText(path, Content);
        }
    }
}
