using RealtimeDebugger.Tests.Harness.Transformer;

namespace RealtimeDebugger.Tests.Integration.Packaging;

/// <summary>The rewriter compiled ahead of time for this machine, published once per run (it takes about half a minute) and shared by the tests that use it.</summary>
/// <remarks>Published the way <c>dotnet dev.cs pack</c> does (<see cref="TransformerPublish"/>), into the layout the package has: one folder per OS and CPU.</remarks>
internal static class NativeTransformer
{
#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    /// <summary>
    /// A folder with a rewriter that is already compiled (<c>&lt;OS and CPU&gt;/&lt;file&gt;</c>, as <c>dotnet dev.cs pack native</c> writes it).
    /// When set, the tests check that file and compile nothing: the release workflow checks the very file it is about to publish.
    /// </summary>
    public const string PrebuiltVariable = "RTD_TEST_NATIVE_TRANSFORMERS";

    private static string? Prebuilt => Environment.GetEnvironmentVariable(PrebuiltVariable) is { Length: > 0 } directory ? Path.GetFullPath(directory) : null;

    /// <summary>Whether the rewriter under test was compiled elsewhere (nothing is known about that compile, such as its warnings).</summary>
    public static bool IsPrebuilt => Prebuilt != null;

    private static readonly Lazy<Task<Published>> Publish = new(PublishAsync);

    /// <summary>null on an OS and CPU the rewriter is not built ahead of time for; the tests that need it are skipped there.</summary>
    public static string? RuntimeIdentifier => TransformerPublish.HostNativeRuntimeIdentifier;

    public const string SkipReason = "the rewriter is not compiled ahead of time for this OS and CPU";

    /// <summary>The folder that holds the folder of each OS and CPU (what the package takes as <c>RtdNativeTransformersDir</c>).</summary>
    public static string Directory => Prebuilt ?? Path.Combine(PackageUserRepository.RepositoryRoot(), "artifacts", "package-smoke", "transformer-native");

    public static Task<Published> PublishedAsync() => Publish.Value;

    private static async Task<Published> PublishAsync()
    {
        var runtimeIdentifier = RuntimeIdentifier ?? throw new InvalidOperationException(SkipReason);
        var output = Path.Combine(Directory, runtimeIdentifier);
        if (IsPrebuilt)
        {
            var prebuilt = Path.Combine(output, TransformerPublish.NativeFileName);
            Assert.True(File.Exists(prebuilt), $"{PrebuiltVariable} is set, but {prebuilt} does not exist");
            if (!OperatingSystem.IsWindows())
            {
                // A file handed over between machines arrives without its execute bit
                File.SetUnixFileMode(prebuilt, File.GetUnixFileMode(prebuilt) | UnixFileMode.UserExecute);
            }

            return new Published(prebuilt, []);
        }

        if (System.IO.Directory.Exists(output))
        {
            System.IO.Directory.Delete(output, recursive: true);
        }

        var result = await TransformerPublish.NativeAsync(PackageUserRepository.RepositoryRoot(), Configuration, runtimeIdentifier, output);
        Assert.True(result.ExitCode == 0, $"{result.Command} failed with exit code {result.ExitCode}:\n{result.Output}");
        return new Published(Path.Combine(output, TransformerPublish.NativeFileName), result.LinkerWarnings);
    }

    /// <param name="LinkerWarnings">The trim and AOT warnings of the publish.</param>
    public sealed record Published(string Executable, IReadOnlyList<string> LinkerWarnings);
}
