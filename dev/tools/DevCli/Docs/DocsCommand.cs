using System.Text;

namespace RealtimeDebugger.DevCli.Docs;

/// <summary>
/// <c>docs moved</c> lists the lines whose text changed while sections were copied between documents;
/// <c>docs stale</c> and <c>docs stamp</c> check and write the marks of the translations.
/// </summary>
internal static class DocsCommand
{
    private const string Usage =
        """
        usage: dotnet dev.cs docs moved <base> [--head <commit>] [<path>...]
               dotnet dev.cs docs stale
               dotnet dev.cs docs stamp <path>...
        """;

    public static int Run(string repositoryRoot, string[] args) => args switch
    {
        ["moved", var baseRef, .. var rest] when !baseRef.StartsWith("--", StringComparison.Ordinal) => Moved(repositoryRoot, baseRef, rest),
        ["stale"] => Stale(repositoryRoot),
        ["stamp", _, ..] => Stamp(repositoryRoot, args[1..]),
        _ => UsageError(),
    };

    private static int UsageError(string? reason = null)
    {
        if (reason is not null)
        {
            Console.Error.WriteLine(reason);
        }

        Console.Error.WriteLine(Usage);
        return 2;
    }

    /// <summary>Lists the translations to look at again. Exit code 1 if there is any (a release stops on it).</summary>
    private static int Stale(string repositoryRoot)
    {
        var translations = ReadWorkingTree(repositoryRoot, path => Translations.OriginalOf(path) is not null);
        var hashes = HashOriginals(repositoryRoot, translations.Keys);
        var stale = 0;
        foreach (var (path, content) in translations.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var original = Translations.OriginalOf(path)!;
            if (Translations.StaleReason(content, original, hashes.GetValueOrDefault(original)) is { } reason)
            {
                Console.WriteLine($"{path}: {reason}");
                stale++;
            }
        }

        Console.WriteLine($"{stale} of {translations.Count} translations to look at again");
        return stale == 0 ? 0 : 1;
    }

    /// <summary>Writes the current hash of the original into the mark of each given translation. Writes nothing if any path is wrong.</summary>
    private static int Stamp(string repositoryRoot, string[] args)
    {
        var paths = args.Select(path => Path.GetRelativePath(repositoryRoot, Path.GetFullPath(path, repositoryRoot)).Replace('\\', '/')).ToList();
        foreach (var path in paths)
        {
            if (Translations.OriginalOf(path) is not { } original || !File.Exists(Path.Combine(repositoryRoot, path)))
            {
                return UsageError($"not a translation: {path}");
            }

            if (!File.Exists(Path.Combine(repositoryRoot, original)))
            {
                return UsageError($"the original of {path} does not exist: {original}");
            }
        }

        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var hashes = HashOriginals(repositoryRoot, paths);
        foreach (var path in paths)
        {
            var full = Path.Combine(repositoryRoot, path);
            var original = Translations.OriginalOf(path)!;
            var mark = new TranslationMark(original, hashes[original]);
            // Read as bytes: File.ReadAllText drops the BOM, which has to stay
            File.WriteAllBytes(full, encoding.GetBytes(mark.WriteTo(encoding.GetString(File.ReadAllBytes(full)))));
            Console.WriteLine($"{path}: {original} @ {mark.Hash}");
        }

        return 0;
    }

    /// <summary>Blob hashes of the originals of the translations, as a commit of the working tree would store them. An original that does not exist is left out.</summary>
    private static Dictionary<string, string> HashOriginals(string repositoryRoot, IEnumerable<string> translations)
    {
        var originals = translations.Select(path => Translations.OriginalOf(path)!)
            .Distinct(StringComparer.Ordinal)
            .Where(path => File.Exists(Path.Combine(repositoryRoot, path)))
            .ToList();

        using var process = Git.StartWithInput(repositoryRoot, "hash-object", "--stdin-paths");
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        using (var input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { NewLine = "\n" })
        {
            foreach (var path in originals)
            {
                input.WriteLine(path);
            }
        }

        process.WaitForExit();
        var hashes = output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return process.ExitCode == 0 && hashes.Length == originals.Count
            ? originals.Zip(hashes).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal)
            : throw new InvalidOperationException($"git hash-object failed: {errors.Result.Trim()}");
    }

    /// <remarks>
    /// The earlier version is a commit; the later version is the working tree (a commit with <c>--head</c>). The targets are the tracked <c>.md</c> files (in the working tree, also new untracked documents).
    /// The exit code is always 0 (the person who reads it judges whether an output line is a fix made while copying or a rewrite).
    /// </remarks>
    private static int Moved(string repositoryRoot, string baseRef, string[] rest)
    {
        string? headRef = null;
        var prefixes = new List<string>();
        for (var index = 0; index < rest.Length; index++)
        {
            if (rest[index] == "--head" && index + 1 < rest.Length)
            {
                headRef = rest[++index];
            }
            else if (rest[index].StartsWith("--", StringComparison.Ordinal))
            {
                return UsageError();
            }
            else
            {
                prefixes.Add(rest[index].Replace('\\', '/').TrimEnd('/'));
            }
        }

        // Redirecting to a file uses the default code page, which garbles the lines of the Japanese documents, so write UTF-8 there. Write to the screen as is
        using var output = Console.IsOutputRedirected
            ? new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true }
            : null;
        var writer = output ?? Console.Out;

        bool Selected(string path) =>
            path.EndsWith(".md", StringComparison.Ordinal)
            && (prefixes.Count == 0 || prefixes.Any(prefix => path == prefix || path.StartsWith(prefix + "/", StringComparison.Ordinal)));

        var before = ReadCommit(repositoryRoot, baseRef, Selected);
        var after = headRef is null ? ReadWorkingTree(repositoryRoot, Selected) : ReadCommit(repositoryRoot, headRef, Selected);
        var report = MovedLines.Compare(before, after);

        var headName = headRef ?? "the working tree";
        Write(writer, $"Removed lines (in {baseRef}, fewer in {headName})", report.Removed);
        Write(writer, $"Added lines (more in {headName})", report.Added);
        writer.WriteLine(
            $"{report.Removed.Count} removed / {report.Added.Count} added / {report.Kept} unchanged lines" +
            $" (documents {before.Count} → {after.Count}. Blank lines, surrounding spaces, link targets and heading levels are not compared)");
        return 0;
    }

    private static void Write(TextWriter writer, string title, IReadOnlyList<DocumentLine> lines)
    {
        writer.WriteLine($"== {title}: {lines.Count}");
        foreach (var line in lines)
        {
            writer.WriteLine($"{line.Path}:{line.Line}  {line.Text.Trim()}");
        }

        writer.WriteLine();
    }

    private static Dictionary<string, string> ReadWorkingTree(string repositoryRoot, Func<string, bool> selected)
    {
        var paths = Git.Output(repositoryRoot, "ls-files", "--cached", "--others", "--exclude-standard")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(selected)
            .Distinct(StringComparer.Ordinal);
        var documents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var full = Path.Combine(repositoryRoot, path);
            if (File.Exists(full))
            {
                documents[path] = File.ReadAllText(full, Encoding.UTF8);
            }
        }

        return documents;
    }

    /// <summary>Reads the documents in a commit with a single <c>git cat-file --batch</c> (starting git per document would be hundreds of times).</summary>
    private static Dictionary<string, string> ReadCommit(string repositoryRoot, string commit, Func<string, bool> selected)
    {
        var paths = Git.Output(repositoryRoot, "ls-tree", "-r", "--name-only", commit)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(selected)
            .ToList();

        using var process = Git.StartWithInput(repositoryRoot, "cat-file", "--batch");
        var errors = process.StandardError.ReadToEndAsync();
        var writing = Task.Run(() =>
        {
            using var input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { NewLine = "\n" };
            foreach (var path in paths)
            {
                input.WriteLine($"{commit}:{path}");
            }
        });

        var stream = process.StandardOutput.BaseStream;
        var documents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var header = ReadHeader(stream).Split(' ');
            if (header is not [_, "blob", var size])
            {
                throw new InvalidOperationException($"git cat-file could not read {commit}:{path} ({string.Join(' ', header)})");
            }

            var buffer = new byte[int.Parse(size, System.Globalization.CultureInfo.InvariantCulture)];
            stream.ReadExactly(buffer);
            stream.ReadByte(); // The line break after the contents
            documents[path] = Encoding.UTF8.GetString(buffer);
        }

        writing.Wait();
        process.WaitForExit();
        return process.ExitCode == 0
            ? documents
            : throw new InvalidOperationException($"git cat-file failed: {errors.Result.Trim()}");
    }

    private static string ReadHeader(Stream stream)
    {
        var bytes = new List<byte>();
        int value;
        while ((value = stream.ReadByte()) is not (-1 or '\n'))
        {
            bytes.Add((byte)value);
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }
}
