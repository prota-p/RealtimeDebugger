using System.Text.RegularExpressions;

namespace RealtimeDebugger.DevCli.Docs;

/// <summary>The mark on the first line of a translation: the original it was made from, and the git blob hash of the original at that time.</summary>
public sealed partial record TranslationMark(string Original, string Hash)
{
    private const string Opening = "<!-- translation-of:";

    /// <summary>Reads the mark from the first line of a document (null if the first line is not exactly a mark).</summary>
    public static TranslationMark? Read(string content)
    {
        var match = Form().Match(FirstLine(content));
        return match.Success ? new TranslationMark(match.Groups[1].Value, match.Groups[2].Value) : null;
    }

    /// <summary>Returns the document with this mark on its first line. Keeps the BOM and the line endings.</summary>
    /// <remarks>A first line that only begins like a mark is replaced too, so that a mark broken by hand does not stay behind as a second line.</remarks>
    public string WriteTo(string content)
    {
        var bom = content.StartsWith('\uFEFF') ? "\uFEFF" : string.Empty;
        var text = content[bom.Length..];
        var firstLine = FirstLine(content);
        if (firstLine.StartsWith(Opening, StringComparison.Ordinal))
        {
            return bom + this + text[firstLine.Length..];
        }

        var lineBreak = text.IndexOf('\n');
        var newLine = lineBreak > 0 && text[lineBreak - 1] == '\r' ? "\r\n" : "\n";
        return bom + this + newLine + newLine + text;
    }

    public override string ToString() => $"{Opening} {Original} @ {Hash} -->";

    private static string FirstLine(string content) => content.TrimStart('\uFEFF').Split('\n', 2)[0].TrimEnd('\r');

    [GeneratedRegex(@"\A<!-- translation-of: (\S+) @ ([0-9a-f]{40}) -->\z")]
    private static partial Regex Form();
}

/// <summary>Which documents are translations, which document each one is made from, and whether its mark is right and current.</summary>
/// <remarks>Shared by <c>docs stale</c> / <c>docs stamp</c> and the governance rule <c>Arch.Docs.TranslationsListed</c>, which does not look at whether the mark is current.</remarks>
public static class Translations
{
    /// <summary>Folder of the documents: the originals and the translations lie in two folders side by side in it.</summary>
    public const string DocumentsFolder = "docs";

    /// <summary>Folder of the Japanese originals.</summary>
    public const string OriginalsFolder = DocumentsFolder + "/ja";

    /// <summary>Folder of the English translations.</summary>
    public const string TranslationsFolder = DocumentsFolder + "/en";

    /// <summary>The English list of all documents. Not a translation, although it lies among them.</summary>
    public const string ListPath = TranslationsFolder + "/README.md";

    /// <summary>Path of the original of a translation (null if the path is not that of a translation). Whether the original exists is not checked.</summary>
    public static string? OriginalOf(string path)
    {
        if (path == "README.md")
        {
            return "README.ja.md";
        }

        return path.StartsWith(TranslationsFolder + "/", StringComparison.Ordinal)
            && path != ListPath
            && path.EndsWith(".md", StringComparison.Ordinal)
                ? OriginalsFolder + path[TranslationsFolder.Length..]
                : null;
    }

    /// <summary>What is wrong with the mark of a translation, apart from being out of date (null if nothing).</summary>
    public static string? MarkProblem(string content, string original)
    {
        var mark = TranslationMark.Read(content);
        if (mark is null)
        {
            return "The first line is not a mark of the form <!-- translation-of: <original> @ <hash> -->";
        }

        return mark.Original == original ? null : $"The mark names {mark.Original}, but the original is {original}";
    }

    /// <summary>Why a translation has to be looked at again (null if it is up to date).</summary>
    /// <param name="currentHash">Blob hash of the original now (null if the original does not exist).</param>
    public static string? StaleReason(string content, string original, string? currentHash)
    {
        if (currentHash is null)
        {
            return $"The original {original} does not exist";
        }

        if (MarkProblem(content, original) is { } problem)
        {
            return problem;
        }

        var hash = TranslationMark.Read(content)!.Hash;
        return hash == currentHash ? null : $"{original} changed after the translation (translated from {hash}, now {currentHash})";
    }
}
