namespace RealtimeDebugger.Observation.Public.FocusLinks;

/// <summary>
/// The components carried in the URL of the Focus (Focus Link), and conversion to and from the URL query (ui/overview.md「関心と URL」).
/// </summary>
/// <remarks>
/// The nesting is the same as the Focus: recording → run → (tick, build → file → (method, statement)). tick belongs to run (a time axis per run), and method and statement are siblings.
/// The project has both which build (<see cref="BuildId"/>) and which project (<see cref="ProjectStableKey"/>).
/// The file is referred to only by relative path (<see cref="FileRelativePath"/>) (it can be looked up in the same build or another build. The fileId of the Map is neither written to nor read from the URL).
/// The node of the Focus (<see cref="ExecutionNodeId"/>) belongs to run, and the hit of the Focus (<see cref="HitSeq"/>) belongs to tick (a hit without a tick is neither written nor read).
/// Only this type holds the form (key names, order, how values are written); reading and writing in the UI and building in the Control API use this same type.
/// </remarks>
/// <param name="MethodIndex">The methodId within the file in the Instrumentation Map.</param>
public sealed record FocusLink(string? RecordingId, Guid? RunId, Guid? BuildId, int? MethodIndex, int? StatementId, ulong? TickSeq)
{
    private const string RecordingKey = "recording";
    private const string RunKey = "run";
    private const string BuildKey = "build";
    private const string ProjectKey = "project";
    private const string PathKey = "path";
    private const string MethodKey = "method";
    private const string StatementKey = "statement";
    private const string NodeKey = "node";
    private const string TickKey = "tick";
    private const string HitKey = "hit";

    private static readonly string[] Keys =
        [RecordingKey, RunKey, BuildKey, ProjectKey, PathKey, MethodKey, StatementKey, NodeKey, TickKey, HitKey];

    /// <summary>
    /// Project of the Focus (ProjectStableKey). Used to look for another build of the same project when the build of <see cref="BuildId"/> is not in the source being read.
    /// null for a project without a key (outside `.rtd/`).
    /// </summary>
    public string? ProjectStableKey { get; init; }

    /// <summary>
    /// File of the Focus (relative path from the project root, separated by `/`). The file with this path is looked up in the Map of the source being read.
    /// </summary>
    public string? FileRelativePath { get; init; }

    /// <summary>Node of the Focus (number of the Execution Node).</summary>
    public long? ExecutionNodeId { get; init; }

    /// <summary>Hit of the Focus (number of the trace event within the run). Meaningful only when the <see cref="TickSeq"/> the hit belongs to is present.</summary>
    public ulong? HitSeq { get; init; }

    public static readonly FocusLink Empty = new(null, null, null, null, null, null);

    public bool IsEmpty => this == Empty;

    /// <summary>
    /// Replaces the Focus components of an absolute URI with this link. The order of the components is fixed from outer to inner, and absent components are not written. Queries outside the Focus vocabulary (added by tools outside the UI. e.g. <c>tab</c> of UiProbe) stay in front as is, and no fragment is kept.
    /// </summary>
    public string ApplyTo(string uri)
    {
        var foreign = QueryOf(uri)
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(pair => !Keys.Contains(KeyOf(pair)));
        var parts = foreign.Concat(Parts()).ToList();
        var left = new Uri(uri).GetLeftPart(UriPartial.Path);
        return parts.Count == 0 ? left : left + "?" + string.Join('&', parts);
    }

    /// <summary>Reads the query of a URI. Unknown keys are ignored, and an unreadable value (not an integer, not a GUID, negative) is treated as that component being absent. The source being read ensures the consistency of the nesting.</summary>
    public static FocusLink Parse(string uri)
    {
        var query = QueryOf(uri);
        if (query.Length == 0)
        {
            return Empty;
        }

        string? recordingId = null;
        Guid? runId = null, buildId = null;
        int? methodIndex = null, statementId = null;
        ulong? tickSeq = null;
        long? nodeId = null;
        ulong? hitSeq = null;
        string? projectStableKey = null, fileRelativePath = null;
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            var value = Uri.UnescapeDataString(separator < 0 ? string.Empty : pair[(separator + 1)..]);
            switch (KeyOf(pair))
            {
                case RecordingKey:
                    recordingId = value.Length > 0 ? value : null;
                    break;
                case RunKey:
                    runId = Guid.TryParse(value, out var run) ? run : null;
                    break;
                case BuildKey:
                    buildId = Guid.TryParse(value, out var build) ? build : null;
                    break;
                case ProjectKey:
                    projectStableKey = value.Length > 0 ? value : null;
                    break;
                case PathKey:
                    fileRelativePath = value.Length > 0 ? value : null;
                    break;
                case MethodKey:
                    methodIndex = Index(value);
                    break;
                case StatementKey:
                    statementId = Index(value);
                    break;
                case NodeKey:
                    nodeId = long.TryParse(value, out var node) && node > 0 ? node : null;
                    break;
                case TickKey:
                    tickSeq = ulong.TryParse(value, out var tick) ? tick : null;
                    break;
                case HitKey:
                    hitSeq = ulong.TryParse(value, out var seq) && seq > 0 ? seq : null;
                    break;
            }
        }

        // A hit belongs to a tick, so a hit without a tick is not read.
        return new FocusLink(recordingId, runId, buildId, methodIndex, statementId, tickSeq)
        {
            ExecutionNodeId = nodeId,
            HitSeq = tickSeq is null ? null : hitSeq,
            ProjectStableKey = projectStableKey,
            FileRelativePath = fileRelativePath,
        };
    }

    private List<string> Parts()
    {
        var parts = new List<string>(Keys.Length);
        Add(parts, RecordingKey, RecordingId);
        Add(parts, RunKey, RunId?.ToString());
        Add(parts, BuildKey, BuildId?.ToString());
        Add(parts, ProjectKey, ProjectStableKey);
        Add(parts, PathKey, FileRelativePath);
        Add(parts, MethodKey, MethodIndex?.ToString());
        Add(parts, StatementKey, StatementId?.ToString());
        Add(parts, NodeKey, ExecutionNodeId?.ToString());
        Add(parts, TickKey, TickSeq?.ToString());
        Add(parts, HitKey, TickSeq is null ? null : HitSeq?.ToString());
        return parts;
    }

    private static string KeyOf(string pair)
    {
        var separator = pair.IndexOf('=');
        return separator < 0 ? pair : pair[..separator];
    }

    private static void Add(List<string> parts, string key, string? value)
    {
        if (value is not null)
        {
            parts.Add(key + "=" + Uri.EscapeDataString(value));
        }
    }

    private static int? Index(string value) => int.TryParse(value, out var index) && index >= 0 ? index : null;

    private static string QueryOf(string uri)
    {
        var start = uri.IndexOf('?');
        if (start < 0)
        {
            return string.Empty;
        }

        var end = uri.IndexOf('#', start);
        return end < 0 ? uri[(start + 1)..] : uri[(start + 1)..end];
    }
}
