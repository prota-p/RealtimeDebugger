using Microsoft.Extensions.Logging;

namespace RealtimeDebugger.Hosts.App.Services;

/// <summary>Result of writing `.rtd/SKILL.md` at startup.</summary>
internal enum RtdSkillOutcome
{
    /// <summary>Not touched because it is the same as the current version.</summary>
    Unchanged,

    /// <summary>Written because it did not exist.</summary>
    Created,

    /// <summary>Rewritten because it was a previous version written by this tool.</summary>
    Updated,

    /// <summary>It was not written by this tool (copied by hand, or the user's own), so it was backed up to `SKILL.previous.md` and then rewritten.</summary>
    ReplacedAfterBackup,

    /// <summary>Could not be written (startup continues).</summary>
    Failed,
}

/// <summary>
/// Rewrites `.rtd/SKILL.md` in the user's repository (the skill an AI agent reads: the steps of the Control API and how to read the output) with the content of the tool's version.
/// Because if copied by hand, old steps would remain even after the tool is upgraded. The content is `.rtd/SKILL.md` of this repository, embedded.
/// </summary>
internal static class RtdSkill
{
    /// <summary>Mark of a skill file written by this tool (it is in the note at the head of the file).</summary>
    public const string Marker = "rtd-managed-skill";

    public const string FileName = "SKILL.md";

    public const string BackupFileName = "SKILL.previous.md";

    private const string ResourceName = "RealtimeDebugger.Hosts.App.RtdSkill.md";

    /// <summary>Content of the skill file embedded in the tool.</summary>
    public static byte[] Content()
    {
        using var stream = typeof(RtdSkill).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded skill file ({ResourceName}) is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>Makes the skill file in the `.rtd` directory <paramref name="content"/> (not touched if the same).</summary>
    public static RtdSkillOutcome Refresh(string rtdDirectory, byte[] content, ILogger logger)
    {
        var path = Path.Combine(rtdDirectory, FileName);
        try
        {
            if (!File.Exists(path))
            {
                File.WriteAllBytes(path, content);
                logger.LogInformation("Wrote {Path} (the skill for AI agents: the Control API and how to read the output).", path);
                return RtdSkillOutcome.Created;
            }

            var existing = File.ReadAllBytes(path);
            var existingText = System.Text.Encoding.UTF8.GetString(existing);
            // A difference only in line endings is regarded as the same (if the user puts the file in git, checkout may change the line endings. Rewriting every time would keep producing a diff).
            if (SameIgnoringLineEndings(existingText, System.Text.Encoding.UTF8.GetString(content)))
            {
                return RtdSkillOutcome.Unchanged;
            }

            if (!existingText.Contains(Marker, StringComparison.Ordinal))
            {
                // A file without the mark is the user's (an old copy, or one they wrote). Back it up so that its content is not lost.
                // Copy only the content (File.Copy also copies the read-only attribute, and the next backup could not overwrite it).
                var backup = Path.Combine(rtdDirectory, BackupFileName);
                File.WriteAllBytes(backup, existing);
                File.WriteAllBytes(path, content);
                logger.LogInformation("Replaced {Path} with this version's skill file; the previous file was kept as {Backup}.", path, backup);
                return RtdSkillOutcome.ReplacedAfterBackup;
            }

            File.WriteAllBytes(path, content);
            logger.LogInformation("Updated {Path} to this version's skill file.", path);
            return RtdSkillOutcome.Updated;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not write {Path}; it may describe another version of the debugger.", path);
            return RtdSkillOutcome.Failed;
        }
    }

    private static bool SameIgnoringLineEndings(string a, string b)
        => string.Equals(a.ReplaceLineEndings("\n"), b.ReplaceLineEndings("\n"), StringComparison.Ordinal);
}
