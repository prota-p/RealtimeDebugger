using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RealtimeDebugger.DevCli.Pack;
using RealtimeDebugger.Tests.Harness.Transformer;

namespace RealtimeDebugger.DevCli.Unity;

/// <summary>
/// Assembles the folder of the instrumentation package for Unity (UPM). The UnityDebuggee inside RTD (<c>unity sync</c>) and
/// the tarball for distribution (<c>pack</c>) use the same form built here.
/// </summary>
/// <remarks>
/// A package installed from a tarball is extracted to a location that Unity cannot rewrite, and assets without a .meta are not imported.
/// So the .meta files are added here. The GUID is decided from the path inside the package so that it does not change when the version is upgraded.
/// </remarks>
internal static class UnityPackage
{
    public const string Name = "com.prota-p.realtimedebugger";

    /// <summary>Folder of the transformer, which the ILPostProcessor looks for next to the runtime DLL (the same name as in TransformerInvocation in src/UnityCodeGen).</summary>
    public const string TransformerDirectoryName = "Transformer~";

    // RtdUnityPlugins.dll is a container for resolving the dependency closure and is not included.
    // Bringing in assemblies that Unity has itself would conflict, but leave this empty until measured (dev/unity/README.md).
    private static readonly string[] Excluded = ["RtdUnityPlugins.dll"];

    /// <summary>Folder where it is assembled inside RTD. The manifest.json of UnityDebuggee points to it with file:.</summary>
    public static string Directory(string repositoryRoot) => Path.Combine(repositoryRoot, "artifacts", "unity", Name);

    public static string TarballName(string version) => $"{Name}-{version}.tgz";

    /// <summary>Dependency closure of the instrumentation runtime (the publish of RtdUnityPlugins). It remains after <see cref="BuildAsync"/>, and pack creates the notices from it.</summary>
    public static string RuntimeClosureDirectory(string repositoryRoot) => Path.Combine(repositoryRoot, "dev", "unity", "RtdUnityPlugins", "publish");

    /// <param name="configuration">Configuration for publish. Release for distribution (pack).</param>
    /// <param name="nativeTransformer">Whether to also compile the transformer ahead of time for this machine (takes about half a minute and needs the C toolchain).</param>
    /// <param name="compiledNativeTransformers">Transformers already compiled ahead of time (one folder per OS and CPU) to bundle instead of compiling here.</param>
    public static async Task<bool> BuildAsync(
        string repositoryRoot, string destination, string version, string configuration, bool nativeTransformer, string? compiledNativeTransformers = null)
    {
        var unity = Path.Combine(repositoryRoot, "dev", "unity");
        var publishDirectory = RuntimeClosureDirectory(repositoryRoot);
        var source = Path.Combine(repositoryRoot, "src", "UnityPackage");

        Console.WriteLine("=== publish the dependency closure ===");
        // dotnet publish -o does not empty the destination, so DLLs of old versions would remain and make "synced but the version does not change" hard to see.
        Folders.Delete(publishDirectory);
        if (!await Dotnet.RunOrReportAsync(
                "publish", Path.Combine(unity, "RtdUnityPlugins", "RtdUnityPlugins.csproj"), "-c", configuration, "-o", publishDirectory, "-v:q", "--nologo"))
        {
            return false;
        }

        Console.WriteLine($"=== reset the package: {destination} ===");
        Folders.Delete(destination);
        var runtime = System.IO.Directory.CreateDirectory(Path.Combine(destination, "Runtime")).FullName;

        foreach (var dll in System.IO.Directory.GetFiles(publishDirectory, "*.dll"))
        {
            if (Excluded.Contains(Path.GetFileName(dll)))
            {
                continue;
            }

            File.Copy(dll, Path.Combine(runtime, Path.GetFileName(dll)));
        }

        // The ILPostProcessor (src/UnityCodeGen) has no csproj; Unity compiles it.
        var codeGen = System.IO.Directory.CreateDirectory(Path.Combine(destination, "Editor", "CodeGen")).FullName;
        foreach (var file in System.IO.Directory.GetFiles(Path.Combine(repositoryRoot, "src", "UnityCodeGen")))
        {
            File.Copy(file, Path.Combine(codeGen, Path.GetFileName(file)));
        }

        // The transformer goes into a folder ending in ~ (Unity does not import it). It is started with dotnet <dll> on every OS, so no apphost (.exe) is output.
        // The one compiled ahead of time for this machine's OS and CPU goes into a folder named after them; the ILPostProcessor tries it first
        Console.WriteLine("=== publish the transformer ===");
        var transformer = Path.Combine(runtime, TransformerDirectoryName);
        if (!PackCommand.Report(await TransformerPublish.PortableAsync(repositoryRoot, configuration, transformer))
            || !(compiledNativeTransformers != null
                ? PackCommand.AddNativeTransformers(compiledNativeTransformers, transformer)
                : !nativeTransformer || await PackCommand.NativeTransformerAsync(repositoryRoot, configuration, transformer)))
        {
            return false;
        }

        WriteManifest(Path.Combine(source, "package.json"), Path.Combine(destination, "package.json"), version);
        File.Copy(Path.Combine(source, "PACKAGE.md"), Path.Combine(destination, "README.md"));
        WriteMetas(destination);
        return true;
    }

    /// <summary>Adds a .meta to each asset (files and folders). Not added inside folders ending in <c>~</c>, because Unity does not look there.</summary>
    /// <remarks>So that things added after assembly (the notice files of pack) also get one, the side that added them calls this again (it rewrites the same contents).</remarks>
    public static void WriteMetas(string packageDirectory) => WriteMetas(packageDirectory, packageDirectory);

    private static void WriteMetas(string packageDirectory, string directory)
    {
        foreach (var entry in System.IO.Directory.EnumerateFileSystemEntries(directory))
        {
            var name = Path.GetFileName(entry);
            if (name.EndsWith('~') || name.EndsWith(".meta", StringComparison.Ordinal))
            {
                continue;
            }

            var isDirectory = System.IO.Directory.Exists(entry);
            File.WriteAllText(entry + ".meta", Meta(Path.GetRelativePath(packageDirectory, entry), isDirectory));
            if (isDirectory)
            {
                WriteMetas(packageDirectory, entry);
            }
        }
    }

    /// <summary>
    /// Packs into the same form as an npm tarball (a gzipped tar whose top folder is <c>package/</c>). Read by Unity's "Install package from tarball".
    /// </summary>
    public static void WriteTarball(string packageDirectory, string tarball)
    {
        using var file = File.Create(tarball);
        using var gzip = new GZipStream(file, CompressionLevel.Optimal);
        using var tar = new TarWriter(gzip, TarEntryFormat.Ustar);
        var files = System.IO.Directory.GetFiles(packageDirectory, "*", SearchOption.AllDirectories)
            .Select(path => (Path: path, Entry: "package/" + Path.GetRelativePath(packageDirectory, path).Replace('\\', '/')))
            .OrderBy(item => item.Entry, StringComparer.Ordinal);
        foreach (var (path, entry) in files)
        {
            tar.WriteEntry(path, entry);
        }
    }

    /// <summary>
    /// Rereads the written tarball and checks that it is in a form Unity can install. Returns what is wrong (empty means it passed).
    /// </summary>
    /// <remarks>
    /// Assets missing a .meta are silently ignored by Unity when installed from a tarball (it does not recreate them, because the location cannot be rewritten).
    /// Breakage that would go unnoticed without opening Unity is stopped here, as far as it can be detected without Unity.
    /// </remarks>
    public static IReadOnlyList<string> VerifyTarball(string tarball, string version)
    {
        var problems = new List<string>();
        var files = ReadTarball(tarball, problems);
        VerifyManifest(files, version, problems);
        VerifyMetas(files, problems);

        string[] required =
        [
            "Runtime/RealtimeDebugger.Instrumentation.dll",
            $"Runtime/{TransformerDirectoryName}/RealtimeDebugger.Transformation.dll",
            "Editor/CodeGen/RtdILPostProcessor.cs",
        ];
        problems.AddRange(required.Where(path => !files.ContainsKey(path)).Select(path => $"missing {path}"));
        if (!files.Keys.Any(path => path.StartsWith("Editor/CodeGen/", StringComparison.Ordinal) && path.EndsWith(".asmdef", StringComparison.Ordinal)))
        {
            problems.Add("missing the asmdef in Editor/CodeGen/");
        }

        problems.AddRange(files.Keys.Where(path => Excluded.Contains(Path.GetFileName(path))).Select(path => $"excluded file is packed: {path}"));
        return problems;
    }

    /// <summary>
    /// Checks a tarball that Unity's <c>upm pack</c> signed from the assembled folder. Returns what is wrong (empty means it passed).
    /// </summary>
    /// <remarks>
    /// Signing adds the signature <see cref="AttestationFile"/> and writes <c>repository</c> (the git origin and commit of the folder) into package.json; nothing else may change.
    /// The signature itself is not checked here (only Unity checks it, when the package is installed).
    /// </remarks>
    public static IReadOnlyList<string> VerifySigned(string signedTarball, string packageDirectory, SignedOrigin origin)
    {
        var problems = new List<string>();
        var signed = ReadTarball(signedTarball, problems);
        var assembled = System.IO.Directory.GetFiles(packageDirectory, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(packageDirectory, path).Replace('\\', '/'), File.ReadAllBytes, StringComparer.Ordinal);

        if (!signed.TryGetValue(AttestationFile, out var signature) || signature.Length == 0)
        {
            problems.Add($"no signature ({AttestationFile})");
        }

        problems.AddRange(assembled.Keys.Where(path => !signed.ContainsKey(path)).Order(StringComparer.Ordinal).Select(path => $"missing {path}"));
        problems.AddRange(signed.Keys
            .Where(path => path != AttestationFile && !assembled.ContainsKey(path))
            .Order(StringComparer.Ordinal)
            .Select(path => $"added {path}"));
        problems.AddRange(assembled
            .Where(file => file.Key != "package.json" && signed.TryGetValue(file.Key, out var bytes) && !bytes.AsSpan().SequenceEqual(file.Value))
            .Select(file => file.Key)
            .Order(StringComparer.Ordinal)
            .Select(path => $"changed {path}"));

        if (signed.TryGetValue("package.json", out var signedManifest) && assembled.TryGetValue("package.json", out var assembledManifest))
        {
            var manifest = JsonNode.Parse(signedManifest)!.AsObject();
            VerifyOrigin(manifest, origin, problems);
            manifest.Remove("repository");
            if (!JsonNode.DeepEquals(manifest, JsonNode.Parse(assembledManifest)))
            {
                problems.Add("changed package.json (other than repository)");
            }
        }

        return problems;
    }

    /// <summary>What a signed package must say about itself: the version released, and the repository and commit it was signed from.</summary>
    public sealed record SignedOrigin(string Version, string RepositoryUrl, string Revision);

    // upm pack writes repository from the git origin and HEAD of the folder it signs. A folder that brought its own .git could name another repository or commit
    private static void VerifyOrigin(JsonObject manifest, SignedOrigin origin, List<string> problems)
    {
        if (manifest["version"]?.GetValueKind() != JsonValueKind.String || (string?)manifest["version"] != origin.Version)
        {
            problems.Add($"package.json version is {manifest["version"]}, expected {origin.Version}");
        }

        // npm also allows repository as a plain string; upm pack writes an object, so anything else is reported, not thrown
        var repository = manifest["repository"] as JsonObject;
        var url = repository?["url"]?.GetValueKind() == JsonValueKind.String ? (string?)repository["url"] : null;
        if (url is null || !string.Equals(NormalizeRepositoryUrl(url), NormalizeRepositoryUrl(origin.RepositoryUrl), StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"package.json repository.url is {url ?? "missing"}, expected {origin.RepositoryUrl}");
        }

        var revision = repository?["revision"]?.GetValueKind() == JsonValueKind.String ? (string?)repository["revision"] : null;
        if (!string.Equals(revision, origin.Revision, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"package.json repository.revision is {revision ?? "missing"}, expected {origin.Revision}");
        }
    }

    private static string NormalizeRepositoryUrl(string url)
    {
        var trimmed = url.Trim().TrimEnd('/');
        return trimmed.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? trimmed[..^".git".Length] : trimmed;
    }

    /// <summary>The signature that <c>upm pack</c> adds at the top of the package (PKCS#7).</summary>
    public const string AttestationFile = ".attestation.p7m";

    /// <summary>The files in the tarball by their path inside the package (without <c>package/</c>).</summary>
    public static IReadOnlyDictionary<string, byte[]> TarballFiles(string tarball) => ReadTarball(tarball, []);

    // The files under package/ by their path inside the package. Entries outside package/ are problems
    private static Dictionary<string, byte[]> ReadTarball(string tarball, List<string> problems)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var file = File.OpenRead(tarball);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        while (tar.GetNextEntry() is { } entry)
        {
            if (entry.EntryType is TarEntryType.Directory)
            {
                continue;
            }

            // Links and other special entries could make a path read differently from the file that was compared
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            {
                problems.Add($"entry of type {entry.EntryType}: {entry.Name}");
                continue;
            }

            if (!entry.Name.StartsWith("package/", StringComparison.Ordinal))
            {
                problems.Add($"entry outside package/: {entry.Name}");
                continue;
            }

            using var content = new MemoryStream();
            entry.DataStream?.CopyTo(content);
            files[entry.Name["package/".Length..]] = content.ToArray();
        }

        return files;
    }

    private static void VerifyManifest(Dictionary<string, byte[]> files, string version, List<string> problems)
    {
        if (!files.TryGetValue("package.json", out var bytes))
        {
            problems.Add("missing package.json");
            return;
        }

        var manifest = JsonNode.Parse(bytes)!.AsObject();
        if ((string?)manifest["name"] != Name)
        {
            problems.Add($"package.json name is {manifest["name"]}, expected {Name}");
        }

        if ((string?)manifest["version"] != version)
        {
            problems.Add($"package.json version is {manifest["version"]}, expected {version}");
        }
    }

    // Assets (files and folders) and .meta files are one-to-one, and GUIDs do not overlap within the package. Unity does not look inside folders ending in ~
    private static void VerifyMetas(Dictionary<string, byte[]> files, List<string> problems)
    {
        var folders = files.Keys
            .SelectMany(path => Ancestors(path))
            .ToHashSet(StringComparer.Ordinal);
        var assets = files.Keys
            .Where(path => !path.EndsWith(".meta", StringComparison.Ordinal))
            .Concat(folders)
            .Where(path => !path.Split('/').Any(part => part.EndsWith('~')))
            .ToHashSet(StringComparer.Ordinal);
        var metas = files.Keys.Where(path => path.EndsWith(".meta", StringComparison.Ordinal)).ToList();

        problems.AddRange(assets.Where(asset => !files.ContainsKey(asset + ".meta")).Order(StringComparer.Ordinal).Select(asset => $"missing {asset}.meta"));
        problems.AddRange(metas.Where(meta => !assets.Contains(meta[..^".meta".Length])).Select(meta => $"{meta} has no asset"));
        problems.AddRange(metas
            .GroupBy(meta => Encoding.UTF8.GetString(files[meta]).Split('\n').FirstOrDefault(line => line.StartsWith("guid: ", StringComparison.Ordinal)))
            .Where(group => group.Key is null || group.Count() > 1)
            .Select(group => group.Key is null ? $"no guid in {string.Join(", ", group)}" : $"same {group.Key} in {string.Join(", ", group)}"));
    }

    private static IEnumerable<string> Ancestors(string path)
    {
        for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
        {
            yield return path[..slash];
        }
    }

    /// <summary>The same form that Unity 6 writes with the default import settings (DLLs are for all platforms and auto-referenced).</summary>
    internal static string Meta(string relativePath, bool isDirectory)
    {
        var guid = Guid(relativePath);
        if (isDirectory)
        {
            return $"""
                fileFormatVersion: 2
                guid: {guid}
                folderAsset: yes
                DefaultImporter:
                  externalObjects: {"{}"}
                  userData:
                  assetBundleName:
                  assetBundleVariant:

                """.ReplaceLineEndings("\n");
        }

        if (relativePath.EndsWith(".asmdef", StringComparison.Ordinal))
        {
            return $"""
                fileFormatVersion: 2
                guid: {guid}
                AssemblyDefinitionImporter:
                  externalObjects: {"{}"}
                  userData:
                  assetBundleName:
                  assetBundleVariant:

                """.ReplaceLineEndings("\n");
        }

        return $"fileFormatVersion: 2\nguid: {guid}\n";
    }

    /// <summary>32 hexadecimal digits decided from the package name and the path inside the package (the separator is /).</summary>
    internal static string Guid(string relativePath)
    {
        var key = Name + "/" + relativePath.Replace('\\', '/');
        return Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(key)));
    }

    private static void WriteManifest(string source, string destination, string version)
    {
        var manifest = JsonNode.Parse(File.ReadAllText(source))!.AsObject();
        // Put version right after name (the conventional order of npm and Unity)
        var ordered = new JsonObject();
        foreach (var (key, value) in manifest)
        {
            ordered[key] = value?.DeepClone();
            if (key == "name")
            {
                ordered["version"] = version;
            }
        }

        File.WriteAllText(destination, ordered.ToJsonString(new() { WriteIndented = true }) + "\n");
    }
}
