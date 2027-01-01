using System.Collections.Frozen;
using System.Reflection;
using System.Text.RegularExpressions;

namespace RealtimeDebugger.UI.Components.Shared;

/// <summary>
/// Catalog of the bundled icons (all drawn in-house). Maps <see cref="IconName"/> to SVG files, and reads out
/// the embedded SVG in a form that can become a symbol of the sprite.
/// </summary>
/// <remarks>
/// Shapes are not written in code but held as files in <c>Components/Shared/Icons/</c>. Folders separate the role: <c>general/</c> = general icons (operations and granularity), <c>marks/</c> = observation marks.
/// Read once per process. The symbol id is made from the folder and file name, so the id tells the role.
/// </remarks>
internal static partial class IconCatalog
{
    private const string ResourcePrefix = "icons/";
    private const string General = "general/";
    private const string Marks = "marks/";

    private static readonly FrozenDictionary<IconName, string> Files = new Dictionary<IconName, string>
    {
        [IconName.ChevronUp] = General + "chevron-up",
        [IconName.ChevronDown] = General + "chevron-down",
        [IconName.ChevronRight] = General + "chevron-right",
        [IconName.Maximize] = General + "maximize",
        [IconName.Restore] = General + "restore",
        [IconName.Run] = General + "run",
        [IconName.Project] = General + "project",
        [IconName.File] = General + "file",
        [IconName.Method] = General + "method",
        [IconName.Info] = General + "info",
        [IconName.Close] = General + "close",
        [IconName.Ellipsis] = General + "ellipsis",
        [IconName.Add] = General + "add",
        [IconName.Search] = General + "search",
        [IconName.Camera] = General + "camera",
        [IconName.Statement] = General + "statement",
        [IconName.Edit] = General + "edit",
        [IconName.Note] = General + "note",
        [IconName.Checklist] = General + "checklist",
        [IconName.Eye] = General + "eye",
        [IconName.Layers] = General + "layers",
        [IconName.MarkTrace] = Marks + "trace",
        [IconName.MarkTraceOff] = Marks + "trace-off",
        [IconName.MarkWaitFinite] = Marks + "wait-finite",
        [IconName.MarkWaitInfinite] = Marks + "wait-infinite",
        [IconName.MarkExpression] = Marks + "expression",
        [IconName.MarkProblem] = Marks + "problem",
        [IconName.MarkLoop] = Marks + "loop",
    }.ToFrozenDictionary();

    private static readonly Lazy<IReadOnlyList<IconSymbol>> LoadedSymbols = new(LoadSymbols);

    /// <summary>All symbols put in the sprite (in the order of <see cref="IconName"/>).</summary>
    public static IReadOnlyList<IconSymbol> Symbols => LoadedSymbols.Value;

    /// <summary>The symbol id referenced by the &lt;use&gt; of Icon.</summary>
    public static string SymbolId(IconName name) => Files[name] is var file && file.StartsWith(Marks, StringComparison.Ordinal) ? "rtd-mark-" + file[Marks.Length..] : "rtd-icon-" + file[General.Length..];

    private static IReadOnlyList<IconSymbol> LoadSymbols()
    {
        var assembly = typeof(IconCatalog).Assembly;
        var symbols = new List<IconSymbol>(Files.Count);
        foreach (var (name, file) in Files)
        {
            using var stream = assembly.GetManifestResourceStream(ResourcePrefix + file + ".svg")
                ?? throw new InvalidOperationException($"Icon resource is missing: {file}.svg (IconName.{name}). Add the SVG under Components/Shared/Icons/.");
            using var reader = new StreamReader(stream);
            var svg = reader.ReadToEnd();

            var match = SvgEnvelope().Match(svg);
            if (!match.Success)
            {
                throw new InvalidOperationException($"Icon resource is not a single <svg> element: {file}.svg");
            }

            symbols.Add(new IconSymbol(SymbolId(name), match.Groups["viewBox"].Value, match.Groups["inner"].Value.Trim()));
        }

        return symbols;
    }

    // Takes only the viewBox and the content from the <svg ... viewBox="0 0 16 16" ...>…</svg> (fill="currentColor" is given by the CSS on the symbol side).
    [GeneratedRegex(@"<svg\b[^>]*\bviewBox=""(?<viewBox>[^""]+)""[^>]*>(?<inner>.*)</svg>", RegexOptions.Singleline)]
    private static partial Regex SvgEnvelope();
}

/// <summary>One symbol of the sprite. Inner is the markup of the content of the SVG file (path elements).</summary>
internal sealed record IconSymbol(string Id, string ViewBox, string Inner);
