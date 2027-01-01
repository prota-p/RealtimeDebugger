using RealtimeDebugger.DevCli.Pack;

namespace RealtimeDebugger.DevCli.Unity;

/// <summary>
/// <c>unity sync</c>: reassembles the instrumentation package for Unity (the dependency closure of the instrumentation runtime, the ILPostProcessor, the transformer)
/// in <c>artifacts/unity/</c>. The UnityDebuggee inside RTD installs this folder with file: in manifest.json.
/// <c>--native</c> also compiles the transformer ahead of time for this machine, as the distributed package has it.
/// <c>unity verify-signed &lt;tgz&gt;</c>: checks that a tarball signed with Unity's <c>upm pack</c> holds what <c>pack</c> assembled, and only that, and names the expected version, repository and commit.
/// </summary>
/// <remarks>
/// The destination of sync is a build artifact, so it is not managed by git and is recreated here every time (if committed, it would silently drift from src/).
/// It goes through the same form as the tarball for distribution (pack), so the real-environment tests check the layout used for distribution.
/// </remarks>
internal static class UnityCommand
{
    private const string Usage =
        "usage: dotnet dev.cs unity sync [--native] | unity verify-signed <signed .tgz> --version <v> --repository <url> --revision <commit>";

    public static Task<int> RunAsync(string repositoryRoot, string[] args) => args switch
    {
        ["sync"] => SyncAsync(repositoryRoot, nativeTransformer: false),
        ["sync", "--native"] => SyncAsync(repositoryRoot, nativeTransformer: true),
        ["verify-signed", var tarball, "--version", var version, "--repository", var repository, "--revision", var revision] =>
            Task.FromResult(VerifySigned(repositoryRoot, tarball, new UnityPackage.SignedOrigin(version, repository, revision))),
        _ => Task.FromResult(PrintUsage()),
    };

    private static int PrintUsage()
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }

    private static async Task<int> SyncAsync(string repositoryRoot, bool nativeTransformer)
    {
        // A version used only inside RTD that can be told apart from the versions of the tarballs
        var localVersion = PackCommand.ReleaseVersion(repositoryRoot) + ".dev.local";
        var destination = UnityPackage.Directory(repositoryRoot);
        if (!await UnityPackage.BuildAsync(repositoryRoot, destination, localVersion, "Debug", nativeTransformer))
        {
            return 1;
        }

        Console.WriteLine($"=== done: {destination} ===");
        return 0;
    }

    private static int VerifySigned(string repositoryRoot, string tarball, UnityPackage.SignedOrigin origin)
    {
        var packageDirectory = PackCommand.UnityPackageDirectory(repositoryRoot);
        if (!File.Exists(tarball) || !Directory.Exists(packageDirectory))
        {
            Console.Error.WriteLine($"needs the signed tarball ({tarball}) and the folder that pack assembled ({packageDirectory})");
            return 1;
        }

        var problems = UnityPackage.VerifySigned(tarball, packageDirectory, origin);
        if (problems.Count > 0)
        {
            Console.Error.WriteLine($"the signed tarball {tarball} differs from what pack assembled:");
            foreach (var problem in problems)
            {
                Console.Error.WriteLine("  " + problem);
            }

            return 1;
        }

        Console.WriteLine($"=== {Path.GetFileName(tarball)}: the files pack assembled, the signature, and package.json with repository only;"
            + $" version {origin.Version} from {origin.RepositoryUrl} at {origin.Revision} ===");
        return 0;
    }
}
