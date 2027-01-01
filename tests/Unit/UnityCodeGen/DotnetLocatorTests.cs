using RealtimeDebugger.UnityCodeGen;

namespace RealtimeDebugger.Tests.Unit.UnityCodeGen;

/// <summary>
/// The search order for the <c>dotnet</c> with which the ILPostProcessor of Unity starts the rewriter (code-transformation.md「コード変換方式」).
/// The PATH of the shell does not reach a Unity started from the Hub on a Mac, so it searches as far as the default install locations, and the fallback is a file in UserSettings.
/// </summary>
public sealed class DotnetLocatorTests
{
    private static readonly Dictionary<string, string> MacEnvironment = new()
    {
        ["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin",
        ["HOME"] = "/Users/dev",
    };

    private static readonly Dictionary<string, string> WindowsEnvironment = new()
    {
        ["PATH"] = @"C:\Windows\system32;C:\Program Files\dotnet\",
        ["ProgramFiles"] = @"C:\Program Files",
        ["LOCALAPPDATA"] = @"C:\Users\dev\AppData\Local",
    };

    [Fact]
    public void Locate_ShouldPreferThePathFile_EvenWhenItDoesNotExist()
    {
        // That the specified location does not exist is not silently hidden by another dotnet (the caller makes it an error)
        var located = DotnetLocator.Locate(
            relative => relative == DotnetLocator.PathFileRelativePath ? "  /opt/homebrew/bin/dotnet\n" : null,
            MacEnvironment.GetValueOrDefault,
            _ => true,
            isWindows: false);

        Assert.Equal("/opt/homebrew/bin/dotnet", located);
    }

    [Fact]
    public void Locate_ShouldPreferDotnetRoot_OverPath()
    {
        var environment = new Dictionary<string, string>(MacEnvironment) { ["DOTNET_ROOT"] = "/opt/dotnet/", ["PATH"] = "/usr/local/bin" };

        var located = DotnetLocator.Locate(NoPathFile, environment.GetValueOrDefault, path => path is "/opt/dotnet/dotnet" or "/usr/local/bin/dotnet", isWindows: false);

        Assert.Equal("/opt/dotnet/dotnet", located);
    }

    [Fact]
    public void Locate_ShouldFindTheMacInstaller_WhenPathDoesNotHaveIt()
    {
        var located = DotnetLocator.Locate(NoPathFile, MacEnvironment.GetValueOrDefault, path => path == "/usr/local/share/dotnet/dotnet", isWindows: false);

        Assert.Equal("/usr/local/share/dotnet/dotnet", located);
    }

    [Fact]
    public void Locate_ShouldFindDotnetInstallScriptDefault_LastOnUnix()
    {
        var located = DotnetLocator.Locate(NoPathFile, MacEnvironment.GetValueOrDefault, path => path == "/Users/dev/.dotnet/dotnet", isWindows: false);

        Assert.Equal("/Users/dev/.dotnet/dotnet", located);
    }

    [Fact]
    public void Locate_ShouldUseTheExeAndSemicolonPath_OnWindows()
    {
        var located = DotnetLocator.Locate(NoPathFile, WindowsEnvironment.GetValueOrDefault, path => path == @"C:\Program Files\dotnet\dotnet.exe", isWindows: true);

        Assert.Equal(@"C:\Program Files\dotnet\dotnet.exe", located);
    }

    [Fact]
    public void Locate_ShouldFindTheUserLocalInstall_OnWindows()
    {
        var environment = new Dictionary<string, string>(WindowsEnvironment) { ["PATH"] = @"C:\Windows\system32" };

        var located = DotnetLocator.Locate(NoPathFile, environment.GetValueOrDefault, path => path == @"C:\Users\dev\AppData\Local\Microsoft\dotnet\dotnet.exe", isWindows: true);

        Assert.Equal(@"C:\Users\dev\AppData\Local\Microsoft\dotnet\dotnet.exe", located);
    }

    [Fact]
    public void Locate_ShouldReturnNull_WhenNothingIsFound()
    {
        Assert.Null(DotnetLocator.Locate(NoPathFile, MacEnvironment.GetValueOrDefault, _ => false, isWindows: false));
    }

    [Fact]
    public void Locate_ShouldIgnoreABlankPathFile()
    {
        var located = DotnetLocator.Locate(_ => " \n", MacEnvironment.GetValueOrDefault, path => path == "/usr/share/dotnet/dotnet", isWindows: false);

        Assert.Equal("/usr/share/dotnet/dotnet", located);
    }

    private static string? NoPathFile(string relative) => null;
}
