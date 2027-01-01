namespace RealtimeDebugger.UI.Arrangement;

/// <summary>
/// Mapping between the selected arrangement and the URL (`arrangement=trace`). The key is not written for the code-centered arrangement. An unknown value is read as code-centered.
/// A vocabulary separate from the Focus Link (`FocusLink`): the arrangement is not part of a link handed to others but how that Viewpoint looks.
/// </summary>
internal static class PaneArrangementUrl
{
    public const string Key = "arrangement";

    /// <summary>The arrangement the URL states. Code-centered when the key is absent or the value is unknown.</summary>
    public static PaneArrangement Parse(string uri)
    {
        var queryStart = uri.IndexOf('?', StringComparison.Ordinal);
        if (queryStart < 0)
        {
            return PaneArrangements.Code;
        }

        var fragmentStart = uri.IndexOf('#', queryStart);
        var query = fragmentStart < 0 ? uri[(queryStart + 1)..] : uri[(queryStart + 1)..fragmentStart];
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            if (separator > 0 && pair[..separator] == Key)
            {
                return PaneArrangements.Find(Uri.UnescapeDataString(pair[(separator + 1)..])) ?? PaneArrangements.Code;
            }
        }

        return PaneArrangements.Code;
    }

    /// <summary>Copies the arrangement to the URL. Other keys keep both their order and values. If code-centered, the key is removed.</summary>
    public static string ApplyTo(string uri, PaneArrangement arrangement)
    {
        var fragmentStart = uri.IndexOf('#', StringComparison.Ordinal);
        var fragment = fragmentStart < 0 ? string.Empty : uri[fragmentStart..];
        var withoutFragment = fragmentStart < 0 ? uri : uri[..fragmentStart];
        var queryStart = withoutFragment.IndexOf('?', StringComparison.Ordinal);
        var path = queryStart < 0 ? withoutFragment : withoutFragment[..queryStart];
        var pairs = queryStart < 0
            ? []
            : withoutFragment[(queryStart + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Where(pair => pair != Key && !pair.StartsWith(Key + "=", StringComparison.Ordinal))
                .ToList();

        if (!ReferenceEquals(arrangement, PaneArrangements.Code))
        {
            pairs.Add($"{Key}={Uri.EscapeDataString(arrangement.Name)}");
        }

        return pairs.Count == 0 ? path + fragment : $"{path}?{string.Join('&', pairs)}{fragment}";
    }
}
