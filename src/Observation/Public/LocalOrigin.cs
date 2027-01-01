namespace RealtimeDebugger.Observation.Public;

/// <summary>The names that the debugger's endpoints regard as "came from the same PC", and the rules for allowing a browser's <c>Origin</c> header.</summary>
/// <remarks>
/// A page of another site cannot forge Origin, so this decides where a request from a browser came from. The debuggee endpoint does not look at the port for
/// localhost names (<see cref="IsAllowed"/>. A Blazor WebAssembly debuggee comes from another port of localhost). The UI endpoint lets through only pages of its
/// own port (<see cref="IsOwnPage"/>). The Control API does not accept requests that carry an Origin.
/// </remarks>
public static class LocalOrigin
{
    /// <summary>Response header that names the check that rejected (<c>loopback</c>, <c>host</c>, <c>origin</c>, <c>fetch-site</c>, <c>token</c>, <c>content-type</c>) when an endpoint check rejects.</summary>
    /// <remarks>A mark that lets the protection tests confirm that it was that check that rejected.</remarks>
    public const string RejectedHeader = "X-Rtd-Rejected";

    /// <summary>Localhost names (in the form compared as the name in the Host header and Origin. IPv6 has square brackets).</summary>
    public static IReadOnlyList<string> LocalHostNames { get; } = ["localhost", "127.0.0.1", "[::1]"];

    /// <summary>Whether the name is a localhost name (case-insensitive).</summary>
    public static bool IsLocalHostName(string host)
        => LocalHostNames.Contains(host, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether to allow the value of an <c>Origin</c> header. Allowed if the scheme is http or https and the name is a localhost name or one of <paramref name="extraHosts"/>.
    /// A broken value, <c>null</c> (sent by a sandboxed iframe and the like), and a value with a path are not allowed.
    /// </summary>
    public static bool IsAllowed(string origin, IReadOnlyCollection<string> extraHosts)
        => TryParse(origin, out var uri)
           && (IsLocalHostName(uri.Host) || extraHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Whether the value of an <c>Origin</c> header belongs to the own page of the endpoint listening on <paramref name="port"/>. Allowed when it is <c>http</c> with a
    /// localhost name and the same port, or when it is one of <paramref name="extraOrigins"/> (the outward origins of relays, in the form of <see cref="TryNormalize"/>.
    /// The endpoint cannot know them, so the user states them).
    /// </summary>
    /// <remarks>
    /// Used by endpoints that verify the peer by cookie. Cookies are not separated by port or scheme, and <c>SameSite</c> also treats another port as the same site, so the
    /// cookie is also attached to requests from pages on another port of the same name. Only the scheme and port of Origin can tell them apart.
    /// </remarks>
    public static bool IsOwnPage(string origin, int port, IReadOnlyCollection<string> extraOrigins)
        => TryParse(origin, out var uri)
           // Check localhost names first: even if extraOrigins contains a localhost name, another port of localhost is not let through.
           && (IsLocalHostName(uri.Host)
               ? uri.Scheme == Uri.UriSchemeHttp && uri.Port == port
               : extraOrigins.Contains(Normalize(uri), StringComparer.Ordinal));

    /// <summary>
    /// Reads the value of an <c>Origin</c> header into the form that is compared: <c>scheme://name:port</c>, in lower case, with the port always written
    /// (a browser omits the default port of the scheme, and a user may write it). Fails for the values <see cref="IsAllowed"/> does not allow.
    /// </summary>
    public static bool TryNormalize(string origin, out string normalized)
    {
        var parsed = TryParse(origin, out var uri);
        normalized = parsed ? Normalize(uri) : string.Empty;
        return parsed;
    }

    // IdnHost: a browser sends a non-ASCII name in its ASCII form, and a user may write either. It drops the brackets of IPv6, which the form needs to be read back.
    private static string Normalize(Uri uri)
        => $"{uri.Scheme}://{(uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost)}:{uri.Port}";

    private static bool TryParse(string origin, out Uri uri)
    {
        if (Uri.TryCreate(origin, UriKind.Absolute, out var parsed)
            && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps)
            && parsed.UserInfo.Length == 0
            && parsed.PathAndQuery == "/"
            && parsed.Fragment.Length == 0
            && !origin.EndsWith('/'))
        {
            uri = parsed;
            return true;
        }

        uri = null!;
        return false;
    }
}
