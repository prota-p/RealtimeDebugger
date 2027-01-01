using System.Globalization;
using System.Xml.Linq;
using RealtimeDebugger.DevCli.Unity;
using RealtimeDebugger.Tests.Harness.Transformer;

namespace RealtimeDebugger.DevCli.Pack;

/// <summary>
/// <c>pack</c>: builds the instrumentation package (RealtimeDebugger.Instrumentation) and the debugger tool (RealtimeDebugger),
/// puts them in the user's local feed, and shows how to use them in external projects. The instrumentation package for Unity (a UPM tarball) is also put next to it with the same version.
/// </summary>
/// <remarks>
/// The version changes on every build (if the same version were rebuilt, the user's NuGet cache would keep returning the old contents).
/// The notice files are created with NoticeForge from the dependencies bundled in the package (the publish output).
/// </remarks>
internal static class PackCommand
{
    private const string InstrumentationId = "RealtimeDebugger.Instrumentation";
    private const string ToolId = "RealtimeDebugger";
    private const string FeedKey = "rtd-local";

    private const string NoticesFileName = "THIRD-PARTY-NOTICES.txt";

    /// <summary>Number of versions to keep in the feed (per package).</summary>
    private const int KeptVersions = 5;

    public static async Task<int> RunAsync(string repositoryRoot, string[] args)
    {
        // native <directory>: only compiles the transformer ahead of time for this machine (the release workflow builds each OS on its own runner)
        if (args is ["native", var nativeOutput])
        {
            if (TransformerPublish.HostNativeRuntimeIdentifier == null)
            {
                Console.Error.WriteLine($"the transformer is not compiled ahead of time for this OS and CPU (only {string.Join(", ", TransformerPublish.NativeRuntimeIdentifiers)})");
                return 1;
            }

            // The version of the .NET runtime inside the executable goes with it: the notices that pack writes name one version for every OS
            var directory = Path.GetFullPath(nativeOutput);
            if (!await NativeTransformerAsync(repositoryRoot, "Release", directory) || NativeRuntime(repositoryRoot) is not { } compiledWith)
            {
                return 1;
            }

            File.WriteAllText(Path.Combine(directory, TransformerPublish.HostNativeRuntimeIdentifier, NativeRuntimeFileName), compiledWith + "\n");
            return 0;
        }

        // --native <directory>: also bundles the transformers that `pack native` compiled on other machines
        string? otherNativeTransformers = null;
        if (args is [.. var leading, "--native", var nativeInput])
        {
            otherNativeTransformers = Path.GetFullPath(nativeInput);
            args = leading;
        }

        if (args is not ([] or ["--release"]))
        {
            Console.Error.WriteLine("usage: dotnet dev.cs pack [--release] [--native <directory>] | pack native <directory>");
            return 2;
        }

        // --release: the bare released version, for the release workflow only. The packages stay in artifacts/pack/packages/ (not the local feed)
        var release = args is ["--release"];
        var releaseVersion = ReleaseVersion(repositoryRoot);
        var version = release ? releaseVersion : Version(releaseVersion, DateTime.UtcNow);
        var feed = FeedDirectory();
        if (!release && Directory.GetFiles(Directory.CreateDirectory(feed).FullName, $"*.{version}.nupkg").Length != 0)
        {
            Console.Error.WriteLine($"version {version} is already in the feed; run again in a minute (a rebuilt package with the same version is hidden by the NuGet cache)");
            return 1;
        }

        var work = Path.Combine(repositoryRoot, "artifacts", "pack");
        Folders.Delete(work);
        var packages = Path.Combine(work, "packages");
        var config = Path.Combine(repositoryRoot, "noticeforge.json");

        Console.WriteLine($"=== {version} ===");

        // Instrumentation: the runtime dependencies that go into the user's app flow as package dependencies. Only the dependencies of the transformer under tools\ are bundled
        var transformer = Path.Combine(work, "transformer");
        var transformerNotices = Path.Combine(work, "notices", "transformer.txt");
        // The transformer compiled ahead of time for this machine's OS and CPU goes next to it (one folder per OS and CPU; none where it is not built ahead of time)
        var nativeTransformers = Path.Combine(work, "transformer-native");
        Directory.CreateDirectory(nativeTransformers);
        if (!Report(await TransformerPublish.PortableAsync(repositoryRoot, "Release", transformer))
            || !await NativeTransformerAsync(repositoryRoot, "Release", nativeTransformers)
            || !AddNativeTransformers(otherNativeTransformers, nativeTransformers)
            || !await TransformerNoticesAsync(repositoryRoot, transformer, otherNativeTransformers, nativeTransformers, config, transformerNotices)
            || !await PackAsync(
                Path.Combine(repositoryRoot, "src", "Instrumentation", "RealtimeDebugger.Instrumentation.csproj"), version, packages,
                $"-p:RtdTransformerNotices={transformerNotices}", $"-p:RtdNativeTransformersDir={nativeTransformers}{Path.DirectorySeparatorChar}"))
        {
            return 1;
        }

        // Debugger: bundle all the contents of the tool (the publish output).
        // The host builds the screen capture through an MSBuild task, not a project reference, so publishing the host does not restore it
        var tool = Path.Combine(work, "tool");
        var toolNotices = Path.Combine(work, "notices", "tool.txt");
        if (!await Dotnet.RunOrReportAsync("restore", Path.Combine(repositoryRoot, "src", "WindowsScreenCapture", "RealtimeDebugger.WindowsScreenCapture.csproj"), "-v:q", "--nologo")
            || !await PublishAsync(Path.Combine(repositoryRoot, "src", "Hosts", "App", "RealtimeDebugger.Hosts.App.csproj"), tool)
            || !await NoticesAsync(repositoryRoot, tool, config, toolNotices)
            || !await PackAsync(Path.Combine(repositoryRoot, "src", "Hosts", "App", "RealtimeDebugger.Hosts.App.csproj"), version, packages, $"-p:RtdToolNotices={toolNotices}"))
        {
            return 1;
        }

        // Unity: the runtime dependencies are also bundled in the tarball, so create the notices for the runtime closure in addition to the transformer
        var unityPackage = UnityPackageDirectory(repositoryRoot);
        var tarball = Path.Combine(packages, UnityPackage.TarballName(version));
        if (!await UnityPackage.BuildAsync(repositoryRoot, unityPackage, version, "Release", nativeTransformer: true, compiledNativeTransformers: nativeTransformers)
            || !await NoticesAsync(repositoryRoot, UnityPackage.RuntimeClosureDirectory(repositoryRoot), config, Path.Combine(unityPackage, NoticesFileName)))
        {
            return 1;
        }

        File.Copy(transformerNotices, Path.Combine(unityPackage, "Runtime", UnityPackage.TransformerDirectoryName, NoticesFileName));
        UnityPackage.WriteMetas(unityPackage);
        UnityPackage.WriteTarball(unityPackage, tarball);
        if (UnityPackage.VerifyTarball(tarball, version) is { Count: > 0 } problems)
        {
            Console.Error.WriteLine($"the Unity package {tarball} cannot be installed as is:");
            foreach (var problem in problems)
            {
                Console.Error.WriteLine("  " + problem);
            }

            return 1;
        }

        if (release)
        {
            // A release without one of them would still work (the build falls back to the IL transformer), so nothing else would notice
            if (MissingNativeTransformers(Path.Combine(packages, $"{InstrumentationId}.{version}.nupkg"), tarball) is { Count: > 0 } missing)
            {
                Console.Error.WriteLine($"the ahead-of-time transformer is missing or wrong: {string.Join(", ", missing)} (compile it on that OS with 'pack native <directory>' and pass --native <directory>)");
                return 1;
            }

            Console.WriteLine($"=== done: {version} in {packages} (the Unity package to sign: {unityPackage}) ===");
            return 0;
        }

        foreach (var package in Directory.GetFiles(packages, "*.nupkg"))
        {
            File.Copy(package, Path.Combine(feed, Path.GetFileName(package)));
        }

        var unityDirectory = UnityDirectory();
        File.Copy(tarball, Path.Combine(Directory.CreateDirectory(unityDirectory).FullName, Path.GetFileName(tarball)));

        PruneFeed(feed, InstrumentationId, version);
        PruneFeed(feed, ToolId, version);
        PruneTarballs(unityDirectory, Path.GetFileName(tarball));
        var toolConfig = WriteToolConfig(feed);
        PrintUsage(feed, toolConfig, version, FloatingVersion(releaseVersion), Path.Combine(unityDirectory, Path.GetFileName(tarball)));
        return 0;
    }

    /// <summary>
    /// NuGet configuration for installing the tool (the local feed only). <c>--add-source</c> only adds a source and nuget.org is still searched,
    /// so if someone hijacks a name that we have not yet taken on nuget.org, that version could be selected.
    /// </summary>
    internal static string WriteToolConfig(string feed)
    {
        var path = Path.Combine(Path.GetDirectoryName(feed)!, "tool-nuget.config");
        File.WriteAllText(path, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <!-- Written by dotnet dev.cs pack. Installs the RealtimeDebugger tool only from the local feed -->
            <configuration>
              <packageSources>
                <clear />
                <add key="{FeedKey}" value="{feed}" />
              </packageSources>
            </configuration>
            """);
        return path;
    }

    /// <summary>The last released version (<c>RtdReleaseVersion</c> in <c>src/Packaging.props</c>), common to the 3 packages.</summary>
    internal static string ReleaseVersion(string repositoryRoot)
    {
        var props = Path.Combine(repositoryRoot, "src", "Packaging.props");
        return XDocument.Load(props).Descendants("RtdReleaseVersion").SingleOrDefault()?.Value.Trim() is { Length: > 0 } version
            ? version
            : throw new InvalidOperationException($"RtdReleaseVersion not found in {props}");
    }

    /// <summary>
    /// Local version: the released version with <c>.dev.</c> and the UTC year, month, day, hour, and minute.
    /// It sorts after that release and before the next, and never takes a released name.
    /// </summary>
    internal static string Version(string releaseVersion, DateTime utcNow) =>
        $"{releaseVersion}.dev.{utcNow.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture)}";

    /// <summary>The floating version that users write: the newest of the released and the local versions of the same <c>major.minor.patch</c>.</summary>
    internal static string FloatingVersion(string releaseVersion) =>
        releaseVersion.Split('-', 2)[0] + "-*";

    /// <summary>The Unity package as pack assembled it (the contents of the tarball). The release workflow signs this folder with <c>upm pack</c>.</summary>
    internal static string UnityPackageDirectory(string repositoryRoot) =>
        Path.Combine(repositoryRoot, "artifacts", "pack", "unity", UnityPackage.Name);

    /// <summary>The local feed. Does not depend on where the RTD repository is (the nuget.config of external projects points to it).</summary>
    internal static string FeedDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RealtimeDebugger", "feed");

    /// <summary>Folder of the Unity tarballs (next to the feed). Unity's Package Manager does not read the feed; it points directly to the file.</summary>
    internal static string UnityDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RealtimeDebugger", "unity");

    /// <summary>
    /// Location of the feed to write in the nuget.config of external projects. On Windows, written with <c>%LOCALAPPDATA%</c> (NuGet expands it).
    /// nuget.config is committed to that repository, so do not leave the user name in it.
    /// </summary>
    internal static string FeedForConfig(string feed)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return OperatingSystem.IsWindows() && feed.StartsWith(local + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? "%LOCALAPPDATA%" + feed[local.Length..]
            : feed;
    }

    /// <summary>Deletes all but the newest <see cref="KeptVersions"/> for each package. The version just built always stays.</summary>
    internal static void PruneFeed(string feed, string packageId, string builtVersion)
    {
        var prefix = packageId + ".0.";
        Prune(
            Directory.GetFiles(feed, prefix + "*.nupkg").Where(path => Path.GetFileName(path).StartsWith(prefix, StringComparison.Ordinal)),
            $"{packageId}.{builtVersion}.nupkg");
    }

    /// <summary>Deletes all but the newest <see cref="KeptVersions"/> tarballs. The one just built always stays.</summary>
    internal static void PruneTarballs(string directory, string builtFileName) =>
        Prune(Directory.GetFiles(directory, UnityPackage.Name + "-0.*.tgz"), builtFileName);

    // Age is the time the file was written, not its name: the names of versions do not sort by age across a change of the released version
    // (0.1.0-alpha.1.dev.* sorts before the earlier 0.1.0-dev.* by name).
    private static void Prune(IEnumerable<string> files, string builtFileName)
    {
        var olderFirst = files
            .Where(path => !string.Equals(Path.GetFileName(path), builtFileName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(File.GetLastWriteTimeUtc)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToList();
        foreach (var old in olderFirst.Take(Math.Max(0, olderFirst.Count - (KeptVersions - 1))))
        {
            File.Delete(old);
        }
    }

    private static Task<bool> PublishAsync(string project, string output) =>
        Dotnet.RunOrReportAsync("publish", project, "-c", "Release", "-o", output, "-p:UseAppHost=false", "-v:q", "--nologo");

    private static Task<bool> PackAsync(string project, string version, string output, params string[] properties) =>
        Dotnet.RunOrReportAsync(["pack", project, "-c", "Release", "-o", output, $"-p:Version={version}", .. properties, "-v:q", "--nologo"]);

    /// <summary>Publishes the ahead-of-time transformer for this machine into <c>&lt;directory&gt;/&lt;os&gt;-&lt;cpu&gt;/</c>. Does nothing where it is not built ahead of time.</summary>
    internal static async Task<bool> NativeTransformerAsync(string repositoryRoot, string configuration, string directory)
    {
        if (TransformerPublish.HostNativeRuntimeIdentifier is not { } runtimeIdentifier)
        {
            return true;
        }

        Console.WriteLine($"=== compile the transformer ahead of time ({runtimeIdentifier}) ===");
        return Report(await TransformerPublish.NativeAsync(repositoryRoot, configuration, runtimeIdentifier, Path.Combine(directory, runtimeIdentifier)));
    }

    /// <summary>Written by <c>pack native</c> next to the executable: the version of the .NET runtime compiled into it.</summary>
    private const string NativeRuntimeFileName = "runtime-version.txt";

    // null (after reporting) when the build of this machine's executable does not name its runtime
    private static string? NativeRuntime(string repositoryRoot)
    {
        var runtimeIdentifier = TransformerPublish.HostNativeRuntimeIdentifier!;
        var dependencies = TransformerPublish.NativeDependencyFile(repositoryRoot, "Release", runtimeIdentifier);
        var version = File.Exists(dependencies) ? TransformerPublish.NativeRuntimeVersion(dependencies, runtimeIdentifier) : null;
        if (version == null)
        {
            Console.Error.WriteLine($"{dependencies} does not name the .NET runtime compiled into the transformer");
        }

        return version;
    }

    /// <summary>
    /// Writes the notices for every form of the transformer in the package. The executables compiled ahead of time hold the .NET runtime, which the IL one does not,
    /// so the notices are made from the list of this machine's executable (the IL one's list plus the runtime).
    /// </summary>
    /// <remarks>
    /// The runtime of another OS is a package of another name with the same license and notices. The file names it in one sentence,
    /// which is true only for the same version: an executable compiled with another version stops the pack.
    /// </remarks>
    private static async Task<bool> TransformerNoticesAsync(
        string repositoryRoot, string transformer, string? otherNativeTransformers, string nativeTransformers, string config, string output)
    {
        if (TransformerPublish.HostNativeRuntimeIdentifier is not { } host)
        {
            return await NoticesAsync(repositoryRoot, transformer, config, output);
        }

        if (NativeRuntime(repositoryRoot) is not { } runtime)
        {
            return false;
        }

        var others = TransformerPublish.NativeRuntimeIdentifiers
            .Where(runtimeIdentifier => runtimeIdentifier != host && Directory.Exists(Path.Combine(nativeTransformers, runtimeIdentifier)))
            .ToList();
        foreach (var runtimeIdentifier in others)
        {
            var file = Path.Combine(otherNativeTransformers!, runtimeIdentifier, NativeRuntimeFileName);
            var theirs = File.Exists(file) ? File.ReadAllText(file).Trim() : "(not recorded)";
            if (theirs != runtime)
            {
                Console.Error.WriteLine($"the {runtimeIdentifier} transformer holds the .NET runtime {theirs}, and the {host} one holds {runtime}; the notices name one version (compile both with the same SDK)");
                return false;
            }
        }

        if (!await NoticesAsync(repositoryRoot, TransformerPublish.NativeDependencyFile(repositoryRoot, "Release", host), config, output))
        {
            return false;
        }

        var preamble = new System.Text.StringBuilder()
            .Append("These notices cover every form of the rewriter in this package. The IL form that dotnet runs holds the components listed below except the .NET runtime.\n")
            .Append($"The executables compiled ahead of time also hold the .NET runtime {runtime}, listed below as Microsoft.NETCore.App.Runtime.{host}.\n");
        foreach (var runtimeIdentifier in others)
        {
            preamble.Append($"The {runtimeIdentifier} executable holds Microsoft.NETCore.App.Runtime.{runtimeIdentifier} {runtime}: the same runtime built for that OS, under the same license and notices.\n");
        }

        File.WriteAllText(output, preamble.Append('\n').Append(File.ReadAllText(output)).ToString());
        return true;
    }

    /// <summary>Copies the folders of other OSes and CPUs from <paramref name="source"/>. The one this machine compiled is kept.</summary>
    internal static bool AddNativeTransformers(string? source, string destination)
    {
        if (source == null)
        {
            return true;
        }

        if (!Directory.Exists(source))
        {
            Console.Error.WriteLine($"--native: {source} does not exist");
            return false;
        }

        var found = 0;
        foreach (var runtimeIdentifier in TransformerPublish.NativeRuntimeIdentifiers)
        {
            var file = Path.Combine(source, runtimeIdentifier, TransformerPublish.NativeFileNameFor(runtimeIdentifier));
            if (!File.Exists(file))
            {
                continue;
            }

            found++;
            if (TransformerPublish.NativeProblem(runtimeIdentifier, file) is { } problem)
            {
                Console.Error.WriteLine($"--native: {file} is {problem}");
                return false;
            }

            var target = Path.Combine(destination, runtimeIdentifier, Path.GetFileName(file));
            if (!File.Exists(target))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }

        if (found == 0)
        {
            Console.Error.WriteLine($"--native: {source} holds no transformer (expected <OS and CPU>{Path.DirectorySeparatorChar}{TransformerPublish.AssemblyName}, as 'pack native' writes it)");
            return false;
        }

        return true;
    }

    /// <summary>The entries that a released instrumentation package and Unity tarball must hold but do not.</summary>
    internal static IReadOnlyList<string> MissingNativeTransformers(string package, string tarball)
    {
        using var archive = System.IO.Compression.ZipFile.OpenRead(package);
        var tarballFiles = UnityPackage.TarballFiles(tarball);
        var missing = new List<string>();
        foreach (var runtimeIdentifier in TransformerPublish.NativeRuntimeIdentifiers)
        {
            var file = TransformerPublish.NativeFileNameFor(runtimeIdentifier);
            var inPackage = $"tools/{runtimeIdentifier}/{file}";
            var inTarball = $"Runtime/{UnityPackage.TransformerDirectoryName}/{runtimeIdentifier}/{file}";
            byte[]? packed = null;
            if (archive.GetEntry(inPackage) is { } entry)
            {
                using var content = new MemoryStream();
                using (var stream = entry.Open())
                {
                    stream.CopyTo(content);
                }

                packed = content.ToArray();
            }

            // What is inside is read back too: an empty file, or one for another OS, would only make every build fall back
            foreach (var (container, path, bytes) in new[] { (package, inPackage, packed), (tarball, inTarball, tarballFiles.GetValueOrDefault(inTarball)) })
            {
                var problem = bytes == null ? "missing" : TransformerPublish.NativeProblem(runtimeIdentifier, bytes.AsSpan(0, Math.Min(bytes.Length, 20)), bytes.Length);
                if (problem != null)
                {
                    missing.Add($"{Path.GetFileName(container)}: {path} ({problem})");
                }
            }
        }

        return missing;
    }

    internal static bool Report(TransformerPublish.PublishResult result)
    {
        if (result.ExitCode != 0)
        {
            Console.Error.WriteLine(result.Output);
            Console.Error.WriteLine($"{result.Command} failed with exit code {result.ExitCode}");
        }

        return result.ExitCode == 0;
    }

    private static async Task<bool> NoticesAsync(string repositoryRoot, string publishDirectory, string config, string output)
    {
        // Local tools (.config/dotnet-tools.json) are looked up from inside the repository
        var startInfo = Dotnet.StartInfo("tool", "run", "noticeforge", "--", "notices", publishDirectory, "-c", config, "-o", output);
        startInfo.WorkingDirectory = repositoryRoot;
        using var process = System.Diagnostics.Process.Start(startInfo)!;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            Console.Error.WriteLine($"noticeforge notices failed for {publishDirectory} (exit code {process.ExitCode}); see the report above");
        }

        return process.ExitCode == 0;
    }

    // The nuget.config of external projects maps RealtimeDebugger* only to the local feed (in packageSourceMapping,
    // the longest matching pattern wins). Without the mapping, nuget.org is searched too, and a higher version under the same, hijacked name could be selected
    private static void PrintUsage(string feed, string toolConfig, string version, string floatingVersion, string tarball)
    {
        Console.WriteLine(
            $"""

            === done: {version} in {feed} ===

            Use it from another project:

              nuget.config (next to the solution). The mapping takes RealtimeDebugger* only from the local feed;
              every other package keeps coming from nuget.org (use the key your nuget.org source has):
                <configuration>
                  <packageSources>
                    <add key="{FeedKey}" value="{FeedForConfig(feed)}" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
                    <packageSource key="{FeedKey}"><package pattern="RealtimeDebugger*" /></packageSource>
                  </packageSourceMapping>
                </configuration>

              the project to instrument (.csproj):
                <PackageReference Include="{InstrumentationId}" Version="{floatingVersion}" />
              a project that already restored an older version keeps it; make it pick this one:
                dotnet restore --force-evaluate

              the debugger (install or update; the config file lists only the local feed):
                dotnet tool update -g {ToolId} --prerelease --configfile "{toolConfig}"

              then:
                1. add the package to the project (above)
                2. run 'rtd' at the repository root. It creates .rtd/ and turns on instrumentation (.rtd/instrument.props)
                3. build and run as usual (Debug; 'dotnet run', or F5 in Visual Studio)
              -p:RtdbInstrument=true or -p:RtdbInstrument=false overrides it for one build

            Use it from a Unity project (Unity 6 or later; the .NET 10 SDK on the machine that runs the Editor):

              Package Manager > + > Install package from tarball... > {tarball}
              then run 'rtd' at the repository root (it creates .rtd/), and press Play.
              Player builds are instrumented only with the scripting define RTD_INSTRUMENT_PLAYER
            """);
    }
}
