using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Hosts.App.Services;

namespace RealtimeDebugger.Tests.Browser.Host;

/// <summary>
/// The rule that rewrites the user's <c>.rtd/SKILL.md</c> at startup with the contents of the tool's version (so that old steps do not remain after the tool is upgraded).
/// If it is the same, it is not touched; one written by this tool is rewritten; one without the mark (copied by hand, written by the user) is backed up and then rewritten.
/// No browser is used (this is the layer that can reference the parts of the host).
/// </summary>
[Trait("Category", "Integration")]
public sealed class RtdSkillTests : IDisposable
{
    private static readonly byte[] Current = Encoding.UTF8.GetBytes($"# .rtd/\n\n> ({RtdSkill.Marker}) v2\n");

    private readonly string _rtd = Directory.CreateTempSubdirectory("rtd-skill-tests-").FullName;

    private string SkillPath => Path.Combine(_rtd, RtdSkill.FileName);

    private string BackupPath => Path.Combine(_rtd, RtdSkill.BackupFileName);

    public void Dispose() => Directory.Delete(_rtd, recursive: true);

    [Fact]
    public void Refresh_ShouldCreate_WhenThereIsNoSkillFile()
    {
        Assert.Equal(RtdSkillOutcome.Created, RtdSkill.Refresh(_rtd, Current, NullLogger.Instance));

        Assert.Equal(Current, File.ReadAllBytes(SkillPath));
    }

    [Fact]
    public void Refresh_ShouldNotTouch_WhenTheFileIsThisVersion()
    {
        File.WriteAllBytes(SkillPath, Current);
        var writtenAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(SkillPath, writtenAt);

        Assert.Equal(RtdSkillOutcome.Unchanged, RtdSkill.Refresh(_rtd, Current, NullLogger.Instance));

        Assert.Equal(writtenAt, File.GetLastWriteTimeUtc(SkillPath));
    }

    /// <summary>A difference only in line endings (LF became CRLF at a git checkout) is regarded as the same, and is not rewritten.</summary>
    [Fact]
    public void Refresh_ShouldNotTouch_WhenOnlyTheLineEndingsDiffer()
    {
        File.WriteAllText(SkillPath, Encoding.UTF8.GetString(Current).ReplaceLineEndings("\r\n"));

        Assert.Equal(RtdSkillOutcome.Unchanged, RtdSkill.Refresh(_rtd, Current, NullLogger.Instance));
    }

    [Fact]
    public void Refresh_ShouldRewriteWithoutBackup_WhenTheFileIsAnotherVersionOfThisTool()
    {
        File.WriteAllText(SkillPath, $"# .rtd/\n\n> ({RtdSkill.Marker}) v1\n");

        Assert.Equal(RtdSkillOutcome.Updated, RtdSkill.Refresh(_rtd, Current, NullLogger.Instance));

        Assert.Equal(Current, File.ReadAllBytes(SkillPath));
        Assert.False(File.Exists(BackupPath));
    }

    [Fact]
    public void Refresh_ShouldKeepTheUsersFile_BeforeRewritingAFileWithoutTheMarker()
    {
        const string copied = "# .rtd/\n\nan old copy, with the user's notes\n";
        File.WriteAllText(SkillPath, copied);

        Assert.Equal(RtdSkillOutcome.ReplacedAfterBackup, RtdSkill.Refresh(_rtd, Current, NullLogger.Instance));

        Assert.Equal(Current, File.ReadAllBytes(SkillPath));
        Assert.Equal(copied, File.ReadAllText(BackupPath));
    }

    [Fact]
    public void Refresh_ShouldGoOn_WhenTheFileCannotBeWritten()
    {
        File.WriteAllText(SkillPath, "# .rtd/\n");
        File.SetAttributes(SkillPath, FileAttributes.ReadOnly);
        try
        {
            Assert.Equal(RtdSkillOutcome.Failed, RtdSkill.Refresh(_rtd, Current, NullLogger.Instance));
            Assert.Equal("# .rtd/\n", File.ReadAllText(SkillPath));
            // The backup copies only the contents (if the read-only attribute were copied too, the next backup could not overwrite it).
            Assert.False(File.GetAttributes(BackupPath).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            File.SetAttributes(SkillPath, FileAttributes.Normal);
        }
    }

    /// <summary>The contents the tool writes are exactly the <c>.rtd/SKILL.md</c> of this repository (the original), and have the mark.</summary>
    [Fact]
    public void Content_ShouldBeThisRepositorysSkillFile_WithTheMarker()
    {
        var content = RtdSkill.Content();

        Assert.Equal(File.ReadAllBytes(Path.Combine(RepositoryRoot(), ".rtd", RtdSkill.FileName)), content);
        Assert.Contains(RtdSkill.Marker, Encoding.UTF8.GetString(content), StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "RealtimeDebugger.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
