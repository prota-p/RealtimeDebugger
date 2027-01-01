using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RealtimeDebugger.Dev.TestInventory;

/// <summary>What one test asserts. Material for drafting a judgment; does not include the inside of helpers outside the class.</summary>
internal sealed record AssertTargets(
    IReadOnlyList<string> Components,
    IReadOnlyList<string> DataAttributes,
    IReadOnlyList<string> Members)
{
    internal static readonly AssertTargets None = new([], [], []);
}

/// <summary>Reads the test source by syntax only, and collects the assert targets from the test method and the methods of the same class called from it.</summary>
internal sealed partial class AssertTargetReader
{
    // Generic names that appear in any test (LINQ, strings, bUnit, AngleSharp, xUnit). Excluded because they do not tell what is being pinned.
    private static readonly HashSet<string> GenericMembers =
    [
        "Assert", "Count", "Length", "Single", "SingleOrDefault", "First", "FirstOrDefault", "Last", "LastOrDefault",
        "Select", "SelectMany", "Where", "Any", "All", "ToList", "ToArray", "ToDictionary", "OrderBy", "OrderByDescending",
        "Skip", "Take", "Distinct", "Concat", "Zip", "Sum", "Max", "Min", "ElementAt", "SequenceEqual", "Cast", "OfType",
        "ToString", "Equals", "Contains", "ContainsKey", "StartsWith", "EndsWith", "Trim", "Split", "Join", "Format",
        "Parse", "Replace", "Substring", "IndexOf", "Empty", "Value", "HasValue", "Key", "Keys", "GetValueOrDefault",
        "Find", "FindAll", "FindComponent", "FindComponents", "GetAttribute", "HasAttribute", "TextContent", "Markup",
        "Instance", "ClassList", "Children", "QuerySelector", "QuerySelectorAll", "ClassName", "Result", "Current",
        "CancellationToken", "Item1", "Item2", "Item3", "nameof",
    ];

    private readonly Dictionary<string, SyntaxNode> _roots = new(StringComparer.OrdinalIgnoreCase);

    internal AssertTargets Read(TestMethodResult test)
    {
        if (!File.Exists(test.SourceFile))
        {
            return AssertTargets.None;
        }

        var root = Root(test.SourceFile);
        var className = test.TypeName[(test.TypeName.LastIndexOfAny(['.', '+']) + 1)..];
        var type = root.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault(candidate => candidate.Identifier.ValueText == className);
        var method = type?.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(candidate => candidate.Identifier.ValueText == test.MethodName);
        if (type is null || method is null)
        {
            return AssertTargets.None;
        }

        var scope = Reachable(type, method);
        return new AssertTargets(
            Sorted(scope.SelectMany(RenderedComponents)),
            Sorted(scope.SelectMany(DataAttributes)),
            Sorted(scope.SelectMany(AssertedMembers)));
    }

    private SyntaxNode Root(string path)
    {
        if (!_roots.TryGetValue(path, out var root))
        {
            root = CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path).GetRoot();
            _roots[path] = root;
        }

        return root;
    }

    /// <summary>The test method and the methods of the same class called from it by name (transitively; picks up tests that moved their asserts out to a helper).</summary>
    private static List<MethodDeclarationSyntax> Reachable(ClassDeclarationSyntax type, MethodDeclarationSyntax start)
    {
        var methods = type.Members.OfType<MethodDeclarationSyntax>().ToLookup(method => method.Identifier.ValueText);
        var reached = new List<MethodDeclarationSyntax> { start };
        var pending = new Queue<MethodDeclarationSyntax>(reached);
        while (pending.TryDequeue(out var method))
        {
            var callees = method.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Select(invocation => invocation.Expression switch
                {
                    SimpleNameSyntax simple => simple.Identifier.ValueText,
                    MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: var name } => name.Identifier.ValueText,
                    _ => null,
                })
                .OfType<string>()
                .SelectMany(name => methods[name]);
            foreach (var callee in callees.Where(callee => !reached.Contains(callee)))
            {
                reached.Add(callee);
                pending.Enqueue(callee);
            }
        }

        return reached;
    }

    /// <summary>The T of `Render&lt;T&gt;`.</summary>
    private static IEnumerable<string> RenderedComponents(SyntaxNode scope) =>
        scope.DescendantNodes()
            .OfType<GenericNameSyntax>()
            .Where(name => name.Identifier.ValueText == "Render" && name.Parent is MemberAccessExpressionSyntax or InvocationExpressionSyntax)
            .SelectMany(name => name.TypeArgumentList.Arguments)
            .Select(argument => argument.ToString());

    /// <summary>`data-*` written in strings. `name=value` if the value in the selector is a literal.</summary>
    private static IEnumerable<string> DataAttributes(SyntaxNode scope) =>
        scope.DescendantTokens()
            .Where(token => token.IsKind(SyntaxKind.StringLiteralToken) || token.IsKind(SyntaxKind.InterpolatedStringTextToken))
            .SelectMany(token => DataAttributePattern().Matches(token.ValueText))
            .Select(match => match.Groups["value"].Success ? $"{match.Groups["name"].Value}={match.Groups["value"].Value}" : match.Groups["name"].Value);

    /// <summary>Member names that appear in the arguments of `Assert.*` (`focus.StatementId` → `StatementId`), and method names called without a receiver (`Shorten(...)`).</summary>
    private static IEnumerable<string> AssertedMembers(SyntaxNode scope) =>
        scope.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(invocation => invocation.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "Assert" } })
            .SelectMany(invocation => invocation.ArgumentList.DescendantNodes())
            .Select(node => node switch
            {
                MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "Assert" } } => null,
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                InvocationExpressionSyntax { Expression: SimpleNameSyntax simple } => simple.Identifier.ValueText,
                _ => null,
            })
            .OfType<string>()
            .Where(name => !GenericMembers.Contains(name));

    private static IReadOnlyList<string> Sorted(IEnumerable<string> values) =>
        values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    // Take the value only for literals closed with `]` (for interpolated ones such as `[data-stmt-id='{id}']`, only the name).
    [GeneratedRegex("""(?<name>data-[a-z0-9]+(?:-[a-z0-9]+)*)(?:=['"]?(?<value>[A-Za-z0-9_.-]+)['"]?\])?""")]
    private static partial Regex DataAttributePattern();
}
