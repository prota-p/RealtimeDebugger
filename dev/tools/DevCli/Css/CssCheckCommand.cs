using System.Text;

namespace RealtimeDebugger.DevCli.Css;

/// <summary>
/// <c>csscheck</c>: reports duplicate declaration blocks in scoped CSS (<c>src/UI/Components/**/*.razor.css</c>).
/// </summary>
/// <remarks>
/// Groups blocks that have at least a given number of declarations in common, and outputs only the groups that span 2 or more files.
/// The exit code is always 0 (the policy allows duplication in the skeleton of containers, so instead of failing, the person who reads it judges whether it is a leaf or a container).
/// </remarks>
internal static class CssCheckCommand
{
    private const int DefaultMinShared = CssDuplicates.DefaultMinShared;
    private const int SelectorColumnLimit = 48;

    public static int Run(string repositoryRoot, string[] args)
    {
        var minShared = DefaultMinShared;
        if (args is ["--min-shared", var value] && int.TryParse(value, out var parsed) && parsed > 0)
        {
            minShared = parsed;
        }
        else if (args.Length > 0)
        {
            Console.Error.WriteLine("usage: dotnet dev.cs csscheck [--min-shared N]");
            return 2;
        }

        // Redirecting to a file uses the default code page, which garbles non-ASCII text in the CSS (such as `content: "· "`), so write UTF-8 there. Write to the screen as is
        using var output = Console.IsOutputRedirected
            ? new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true }
            : null;
        var writer = output ?? Console.Out;

        var componentsRoot = Path.Combine(repositoryRoot, "src", "UI", "Components");
        var files = Directory.Exists(componentsRoot)
            ? Directory.EnumerateFiles(componentsRoot, "*.razor.css", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList()
            : [];
        if (files.Count == 0)
        {
            writer.WriteLine($"Nothing to check: {componentsRoot}");
            return 0;
        }

        var sources = files
            .Select(path => (File: Path.GetRelativePath(componentsRoot, path).Replace('\\', '/'), Text: File.ReadAllText(path)))
            .ToList();
        var totalLines = sources.Sum(source => CountLines(source.Text));
        var groups = CssDuplicates.Report(sources, minShared);

        for (var index = 0; index < groups.Count; index++)
        {
            var group = groups[index];
            writer.WriteLine($"[{index + 1}] {group.Shared.Count} shared declarations in {group.FileCount} files");
            foreach (var line in Render(group))
                writer.WriteLine(line);
            writer.WriteLine();
        }

        writer.WriteLine($"{groups.Count} groups / {files.Count} files / {totalLines} lines (at least {minShared} shared declarations, in 2 or more files)");
        return 0;
    }

    private static IEnumerable<string> Render(CssGroup group)
    {
        var members = group.Members
            .OrderBy(member => member.File, StringComparer.Ordinal)
            .ThenBy(member => member.Selector, StringComparer.Ordinal)
            .ToList();
        var fileWidth = members.Max(member => member.File.Length);
        var selectorWidth = Math.Min(members.Max(member => member.Selector.Length), SelectorColumnLimit);
        yield return $"  shared: {string.Join("; ", group.Shared.Order(StringComparer.Ordinal))}";
        foreach (var member in members)
        {
            var extra = member.Declarations.Where(declaration => !group.Shared.Contains(declaration)).ToList();
            var tail = extra.Count > 0 ? $"  + {string.Join("; ", extra)}" : string.Empty;
            yield return $"  {member.File.PadRight(fileWidth)}  {member.Selector.PadRight(selectorWidth)}{tail}".TrimEnd();
        }
    }

    private static int CountLines(string text)
    {
        var lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        return lines.Length > 0 && lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
    }
}
