using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The shortened form of method names shown in Methods (the display semantics are in ui/overview.md「全体レイアウト」).</summary>
/// <remarks>
/// The Map's <see cref="MethodMapping.MethodName"/> is fully qualified; the prefix is the namespace + the chain of containing types,
/// and for a local function the containing method name is chained too (`MyApp.Svc.Process.Helper(int)`). How far it is redundant
/// cannot be decided from the text of the name alone, so **the prefix shared by all methods in the file** is dropped.
/// A prefix that is not shared is information, so it remains.
/// </remarks>
internal static class MethodDisplayName
{
    /// <summary>The number of characters of the prefix shared by all methods in the file. 0 if there is nothing to drop.</summary>
    public static int SharedPrefixLength(IReadOnlyList<MethodMapping> methods)
    {
        if (methods.Count == 0)
        {
            return 0;
        }

        // The simple member name is always kept. Align with the one that starts earliest among all methods
        var limit = MemberStart(methods[0].MethodName);
        for (var i = 1; i < methods.Count; i++)
        {
            limit = Math.Min(limit, MemberStart(methods[i].MethodName));
        }

        // Compare character by character up to limit, and take the dot boundary just before the match breaks
        var first = methods[0].MethodName;
        var shared = 0;
        for (var i = 0; i < limit; i++)
        {
            for (var m = 1; m < methods.Count; m++)
            {
                var other = methods[m].MethodName;
                if (i >= other.Length || other[i] != first[i])
                {
                    return shared;
                }
            }

            if (first[i] == '.')
            {
                shared = i + 1;
            }
        }

        return shared;
    }

    /// <summary>The display name with <paramref name="sharedPrefixLength"/> characters dropped.</summary>
    /// <remarks>
    /// The shared prefix is determined per file, so <see cref="SharedPrefixLength"/> is computed once per file and passed
    /// (not recomputed no matter how many rows are made for the same file).
    /// </remarks>
    public static string Shorten(string methodName, int sharedPrefixLength) =>
        sharedPrefixLength > 0 && sharedPrefixLength < methodName.Length
            ? methodName[sharedPrefixLength..]
            : methodName;

    /// <summary>
    /// Combines the method names of the statements at one start (in the order of the start) into one display. If they are common up to the last `.`, only what follows is joined with `/`
    /// (<c>Member.Name.get/init</c>, <c>Member.Member(Member)/Member(Guid, string)</c>). Empty names (initializers) and identical names become one.
    /// </summary>
    public static string JoinSameStart(IReadOnlyList<string> names)
    {
        var distinct = names.Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (distinct.Count <= 1)
        {
            return distinct.Count == 0 ? string.Empty : distinct[0];
        }

        var common = distinct[0].Length;
        foreach (var name in distinct.Skip(1))
        {
            var length = 0;
            while (length < common && length < name.Length && name[length] == distinct[0][length])
            {
                length++;
            }

            common = length;
        }

        var prefix = distinct[0].LastIndexOf('.', Math.Max(common - 1, 0)) + 1;
        return distinct[0][..prefix] + string.Join("/", distinct.Select(name => name[prefix..]));
    }

    /// <summary>The start position of the simple member name (= the end of the containing chain).</summary>
    /// <remarks>
    /// Parameter types are short names, so the last dot before the parenthesis is the delimiter of the containing chain.
    /// </remarks>
    private static int MemberStart(string methodName)
    {
        var paren = methodName.IndexOf('(');
        var searchEnd = paren < 0 ? methodName.Length : paren;
        if (searchEnd == 0)
        {
            return 0;
        }

        var dot = methodName.LastIndexOf('.', searchEnd - 1);
        return dot < 0 ? 0 : dot + 1;
    }
}
