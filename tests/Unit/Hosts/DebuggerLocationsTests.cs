using RealtimeDebugger.Hosts.App;

namespace RealtimeDebugger.Tests.Unit.Hosts;

/// <summary>
/// The places the debugger reads and writes. `.rtd` is searched for from where the user is (the current directory),
/// and logs are one file per startup, with old ones deleted by count.
/// </summary>
public sealed class DebuggerLocationsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rtd-locations-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void ChooseRtdRoot_ShouldPreferTheCurrentDirectory_OverTheExecutable()
    {
        // The exe of a dotnet tool is in the tool folder, and a `.rtd` above it does not belong to the user.
        var project = CreateWithRtd("project");
        var tool = CreateWithRtd("tool");
        var current = Directory.CreateDirectory(Path.Combine(project, "src", "App")).FullName;
        var executable = Directory.CreateDirectory(Path.Combine(tool, "bin")).FullName;

        Assert.Equal(project, DebuggerLocations.ChooseRtdRoot(current, executable));
    }

    [Fact]
    public void ChooseRtdRoot_ShouldFallBackToTheExecutable_WhenNothingIsAboveTheCurrentDirectory()
    {
        var repository = CreateWithRtd("repository");
        var executable = Directory.CreateDirectory(Path.Combine(repository, "bin", "Debug")).FullName;
        var current = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;

        Assert.Equal(repository, DebuggerLocations.ChooseRtdRoot(current, executable));
    }

    [Fact]
    public void ChooseRtdRoot_ShouldReturnNull_WhenThereIsNeitherRtdNorAPlaceForIt()
    {
        // A solution counts only in the current directory itself, not above it, and the folder of the exe is never a place for a new one
        File.WriteAllText(Path.Combine(_root, "Above.slnx"), "");
        var current = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;
        var executable = Directory.CreateDirectory(Path.Combine(_root, "b", ".git")).Parent!.FullName;

        // Assumes there is neither `.rtd` nor `.git` above _root (the temp folder). If there is one, the result is not null
        Assert.Null(DebuggerLocations.ChooseRtdRoot(current, executable));
        Assert.False(Directory.Exists(Path.Combine(current, ".rtd")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // a worktree or a submodule
    public void ChooseRtdRoot_ShouldChooseTheNearestGitRoot_WhenThereIsNoRtd(bool gitIsAFolder)
    {
        var outer = Directory.CreateDirectory(Path.Combine(_root, "outer")).FullName;
        Directory.CreateDirectory(Path.Combine(outer, ".git"));
        var repository = Directory.CreateDirectory(Path.Combine(outer, "repository")).FullName;
        var git = Path.Combine(repository, ".git");
        if (gitIsAFolder)
        {
            Directory.CreateDirectory(git);
        }
        else
        {
            File.WriteAllText(git, "gitdir: elsewhere");
        }

        // The git root wins over a solution in the current directory
        var current = Directory.CreateDirectory(Path.Combine(repository, "src")).FullName;
        File.WriteAllText(Path.Combine(current, "App.sln"), "");

        Assert.Equal(repository, DebuggerLocations.ChooseRtdRoot(current, _root));
    }

    [Theory]
    [InlineData("App.sln")]
    [InlineData("App.slnx")]
    public void ChooseRtdRoot_ShouldChooseTheCurrentDirectory_WhenItHasASolutionAndThereIsNoGit(string solution)
    {
        var current = Directory.CreateDirectory(Path.Combine(_root, "unzipped")).FullName;
        File.WriteAllText(Path.Combine(current, solution), "");

        Assert.Equal(current, DebuggerLocations.ChooseRtdRoot(current, _root));
    }

    [Fact]
    public void ChooseRtdRoot_ShouldPreferAnExistingRtd_OverANearerGitRoot()
    {
        var workspace = CreateWithRtd("workspace");
        var repository = Directory.CreateDirectory(Path.Combine(workspace, "repository")).FullName;
        Directory.CreateDirectory(Path.Combine(repository, ".git"));

        Assert.Equal(workspace, DebuggerLocations.ChooseRtdRoot(repository, _root));
    }

    [Fact]
    public void PrepareLogFile_ShouldNameTheFileByStartTime_DownToMilliseconds()
    {
        var path = DebuggerLocations.PrepareLogFile(_root, new DateTime(2026, 11, 27, 10, 15, 30, 123));

        Assert.Equal(Path.Combine(_root, "debugger-20261127-101530-123.log"), path);
    }

    [Fact]
    public void PrepareLogFile_ShouldKeepTheNewestFiles_IncludingTheOneToBeWritten()
    {
        for (var i = 0; i < 12; i++)
        {
            File.WriteAllText(Path.Combine(_root, $"debugger-20261101-0000{i:00}-000.log"), "");
        }

        File.WriteAllText(Path.Combine(_root, "other.txt"), "");

        DebuggerLocations.PrepareLogFile(_root, new DateTime(2026, 11, 27));

        // The 3 oldest are deleted, which makes 10 together with the one to be written. Files that are not logs are not touched
        var left = Directory.GetFiles(_root, "debugger-*.log").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(DebuggerLocations.KeptLogFiles - 1, left.Count);
        Assert.Equal("debugger-20261101-000003-000.log", left[0]);
        Assert.True(File.Exists(Path.Combine(_root, "other.txt")));
    }

    [Fact]
    public void PrepareLogFile_ShouldLeaveAFileInUse_ByAnotherDebugger()
    {
        // Only Windows cannot delete an open file (on other OSes the writer can keep writing even after the file is deleted)
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to delete an open file.");
        var inUse = Path.Combine(_root, "debugger-20261101-000000-000.log");
        for (var i = 1; i < 12; i++)
        {
            File.WriteAllText(Path.Combine(_root, $"debugger-20261101-0000{i:00}-000.log"), "");
        }

        using (new FileStream(inUse, FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            DebuggerLocations.PrepareLogFile(_root, new DateTime(2026, 11, 27));
        }

        Assert.True(File.Exists(inUse));
    }

    private string CreateWithRtd(string name)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        Directory.CreateDirectory(Path.Combine(directory, ".rtd"));
        return directory;
    }
}
