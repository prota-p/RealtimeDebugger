using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.SourceScan;

namespace RealtimeDebugger.Tests.Architecture.UI;

/// <summary>
/// `.razor.js` holds no state (coding-standards-ui.md「JS interop」). If state is split between C# and JS, it is no longer known which is correct,
/// and behavior can no longer be confirmed with bUnit, which does not run JS.
/// </summary>
/// <remarks>
/// A machine cannot distinguish the meaning of state (a judgment C# should hold, or a belonging JS needs), so code forms that hold state are picked up as text,
/// and only exceptions with a written reason pass. It is not a proof but a net that stops oversights. The premise of reading as text is that top-level declarations of a file are written from the start of the line (formatting style).
/// </remarks>
public partial class JsModuleStateTests
{
    public enum StateForm
    {
        /// <summary>Rewritable top-level declaration of a file (`let` / `var`, or a `const` whose value is not a constant. If it creates a container, the content can be rewritten).</summary>
        TopLevelDeclaration,

        /// <summary>Registration of a watcher (event, Observer, timer, waiting for a frame). The called function holds values, and remains after the call.</summary>
        Subscription,

        /// <summary>Write to a property (a property added to an element, window, a held container). Writes of the scroll position are output, so they are excluded.</summary>
        PropertyWrite,
    }

    /// <summary>
    /// Files that hold state for an unavoidable reason. A reason is written for each kind. A kind that is no longer picked up but remains is also red (exceptions do not become stale).
    /// </summary>
    private static readonly Dictionary<string, Dictionary<StateForm, string>> Exceptions = new(StringComparer.Ordinal)
    {
        ["src/UI/Components/Timeline/TimelineViewport.razor.js"] = new()
        {
            [StateForm.TopLevelDeclaration] = "WeakMap to look up what the watch of each container holds (the listeners and Observers needed to release it)",
            [StateForm.Subscription] = "Watch that tells C# about scroll and size changes. They come continuously, so they are thinned out to once per frame (input that only JS can receive)",
            [StateForm.PropertyWrite] = "Writes to what the watch holds (the listeners and the frame it waits for). Nothing a judgment reads: C# holds the position and the range",
        },
        ["src/UI/Components/Shared/VirtualizedList.razor.js"] = new()
        {
            [StateForm.TopLevelDeclaration] = "WeakMap to look up what the watch of each container holds (the listeners and Observers needed to release it)",
            [StateForm.Subscription] = "Watch that tells C# about scroll and size changes. They come continuously, so they are thinned out to once per frame (input that only JS can receive)",
            [StateForm.PropertyWrite] = "Writes to what the watch holds (the listeners and the frame it waits for). Nothing a judgment reads: C# holds the position and the range",
        },
        ["src/UI/Components/Shared/ShortcutKeys.razor.js"] = new()
        {
            [StateForm.Subscription] = "Watch of keydown on document. Only JS can stop the browser default (printing with Ctrl+P). C# holds the way to remove it as the return value",
        },
        ["src/UI/Components/Shared/HoverTips.razor.js"] = new()
        {
            [StateForm.Subscription] = "Watch of the pointer and the keyboard focus on document, the timer of the rest before a text shows, and the watch of texts Blazor writes again. C# holds the way to remove it as the return value",
            [StateForm.PropertyWrite] = "Writes to what the watch holds (the element under the pointer, the texts taken out of it) and to the one box it shows. A round trip to C# per pointer move would be slower than the hover it replaces",
        },
    };

    /// <summary>The scroll position is output of JS (a browser API that C# cannot touch), so it may be written.</summary>
    private static readonly string[] OutputProperties = ["scrollTop", "scrollLeft"];

    [Fact]
    public void JsModules_ShouldNotHoldState()
    {
        var root = FindRepositoryRoot();
        var modules = EnumerateFiles(Path.Combine(root, "src", "UI"), "*.razor.js").ToList();
        ScanGuard.EnsureNotEmpty(modules.Count, ".razor.js files in src/UI");

        var violations = new List<string>();
        foreach (var module in modules)
        {
            var path = Path.GetRelativePath(root, module).Replace('\\', '/');
            var found = Find(File.ReadAllLines(module)).ToList();
            var allowed = Exceptions.GetValueOrDefault(path) ?? [];
            violations.AddRange(found.Where(hit => !allowed.ContainsKey(hit.Form)).Select(hit => $"{path}:{hit.Line} {hit.Form}: {hit.Text}"));
            violations.AddRange(allowed.Keys.Where(form => found.All(hit => hit.Form != form)).Select(form => $"{path} {form}: It is in the exception table but is not picked up (delete the exception)"));
        }

        violations.AddRange(Exceptions.Keys.Where(path => !File.Exists(Path.Combine(root, path))).Select(path => $"{path}: It is in the exception table but the file does not exist"));

        var identity = ArchitecturePolicies.Ui.JsModulesAreStateless;
        Assert.True(
            violations.Count == 0,
            $"[{identity.Id}] {identity.Description}\n" +
            $"Violations:\n{string.Join("\n", violations.Select(violation => "  " + violation))}\n" +
            $"Rule: search the documents for {identity.Id} to read the rule\n" +
            $"Fix: {identity.FixGuidance}");
    }

    /// <summary>The net picks up code forms that hold state, and does not pick up those that do not (the text check does not silently loosen).</summary>
    [Theory]
    [InlineData("const gates = new WeakMap();", StateForm.TopLevelDeclaration)]
    [InlineData("let last = 0;", StateForm.TopLevelDeclaration)]
    [InlineData("export let last = 0;", StateForm.TopLevelDeclaration)]
    [InlineData("    container.addEventListener('scroll', f);", StateForm.Subscription)]
    [InlineData("    const o = new ResizeObserver(f);", StateForm.Subscription)]
    [InlineData("    requestAnimationFrame(f);", StateForm.Subscription)]
    [InlineData("    gate.open = false;", StateForm.PropertyWrite)]
    [InlineData("    window.rtdState = 1;", StateForm.PropertyWrite)]
    [InlineData("    container._last += 1;", StateForm.PropertyWrite)]
    public void Find_ShouldCatch_StatefulForms(string line, StateForm expected) =>
        Assert.Contains(Find([line]), hit => hit.Form == expected);

    [Theory]
    [InlineData("const ModulePath = './x.js';")]
    [InlineData("const Margin = 1;")]
    [InlineData("export function isAtEnd(container) {")]
    [InlineData("    container.scrollTop = top;")]
    [InlineData("    const before = container.scrollTop;")]
    [InlineData("    if (container.scrollTop === before) {")]
    [InlineData("// container.addEventListener('scroll', f);")]
    [InlineData("    return x; // gate.open = false")]
    public void Find_ShouldPass_StatelessForms(string line) =>
        Assert.Empty(Find([line]));

    private static IEnumerable<(int Line, StateForm Form, string Text)> Find(IReadOnlyList<string> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var code = LineComment().Replace(lines[i], "");
            if (TopLevelDeclaration().IsMatch(code) && !ConstantDeclaration().IsMatch(code))
            {
                yield return (i + 1, StateForm.TopLevelDeclaration, code.Trim());
            }

            if (Subscription().IsMatch(code))
            {
                yield return (i + 1, StateForm.Subscription, code.Trim());
            }

            if (PropertyWrite().Matches(code).Any(match => !OutputProperties.Contains(match.Groups["name"].Value)))
            {
                yield return (i + 1, StateForm.PropertyWrite, code.Trim());
            }
        }
    }

    /// <summary>Line comment (the current .razor.js files have no `//` inside a string. A module path starts with `./`).</summary>
    [GeneratedRegex(@"//.*$")]
    private static partial Regex LineComment();

    [GeneratedRegex(@"^(export\s+)?(let|var|const)\s")]
    private static partial Regex TopLevelDeclaration();

    [GeneratedRegex(@"^(export\s+)?const\s+[\w$]+\s*=\s*('[^']*'|""[^""]*""|-?\d+(\.\d+)?|true|false)\s*;\s*$")]
    private static partial Regex ConstantDeclaration();

    [GeneratedRegex(@"\baddEventListener\b|\bnew\s+\w*Observer\b|\brequestAnimationFrame\b|\bsetTimeout\b|\bsetInterval\b")]
    private static partial Regex Subscription();

    /// <summary>`a.b = ` / `a.b += ` / `a.b++` (the comparison `==` is excluded).</summary>
    [GeneratedRegex(@"[\w$\]\)]\s*\.\s*(?<name>[\w$]+)\s*(=(?!=)|\+=|-=|\+\+|--)")]
    private static partial Regex PropertyWrite();
}
