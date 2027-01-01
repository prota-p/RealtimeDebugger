using RealtimeDebugger.Governance;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;

namespace RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;

/// <summary>Observation Set. A named group of configuration and the unit of whole replacement. The rules are in configuration-persistence.md「観測設定の適用モデル」.</summary>
/// <remarks>Only the one current set is active (<see cref="AcceptedObservationConfiguration.CurrentSetId"/>). Rows of other sets can be placed but are not sent.</remarks>
/// <param name="Id">Stable name in kebab-case. Becomes the file name and the URL, and is never changed.</param>
[DomainRole(DomainRole.ValueObject)]
public sealed record ObservationSet(
    string Id,
    string Name,
    IReadOnlyList<ObservationSetRow> Rows,
    string? Note = null)
{
    /// <summary>Id of the set that always exists. The initial value of the current set; without a file, it exists as an empty set.</summary>
    public const string DefaultId = "default";

    public static ObservationSet Empty(string id) => new(id, id, []);

    /// <summary>Whether this is an empty set as created (the same contents as <see cref="Empty"/>). While this holds, the <see cref="DefaultId"/> set has no file.</summary>
    public bool IsPristine => Name == Id && Rows.Count == 0 && Note == null;

    /// <summary>Makes an id from a name (when creating a set on screen). Names that cannot be turned into ASCII get sequential numbers from <c>set-1</c>.</summary>
    /// <param name="isTaken">Whether a set with that id already exists.</param>
    public static string IdFromName(string? name, Func<string, bool> isTaken)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var ch in (name ?? string.Empty).ToLowerInvariant())
        {
            if (ch is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                builder.Append(ch);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().TrimEnd('-');
        if (slug.Length == 0)
        {
            for (var number = 1; ; number++)
            {
                if (!isTaken($"set-{number}"))
                {
                    return $"set-{number}";
                }
            }
        }

        var id = slug;
        for (var suffix = 2; isTaken(id); suffix++)
        {
            id = $"{slug}-{suffix}";
        }

        return id;
    }

    public ObservationSetRow? FindRow(string projectStableKey, int statementId)
        => Rows.FirstOrDefault(row => row.StatementId == statementId && row.ProjectStableKey == projectStableKey);
}

/// <summary>Observation Set Row. What is placed on one statement. Within a set, it is pointed to by project and statement.</summary>
/// <remarks>
/// Holds value recording and a wait if present (null for an absent one). Only value recording has on/off; a wait is just present / absent. Input validation rejects a row with neither of them and no note.
/// Both finite and infinite waits remain in trace-log. Invalid values are not clamped but rejected by input validation.
/// </remarks>
/// <param name="Trace">Value recording. null if not placed.</param>
/// <param name="Wait">Length of the wait. Finite (in milliseconds) or <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>. null for no wait.</param>
/// <param name="Anchor">May be omitted in a request to place a row; a row that has entered the ledger always has it.</param>
[DomainRole(DomainRole.ValueObject)]
public sealed record ObservationSetRow(
    string ProjectStableKey,
    int StatementId,
    TraceIntent? Trace,
    TimeSpan? Wait,
    StatementAnchor? Anchor,
    string? Note = null)
{
    private static readonly IReadOnlyList<string> NoExpressions = [];

    /// <summary>Limit of a finite wait. Not a rule about length, but the maximum that the sent form (int milliseconds) can represent.</summary>
    public static readonly TimeSpan MaxFiniteWait = TimeSpan.FromMilliseconds(int.MaxValue);

    /// <summary>A finite wait is a whole number of milliseconds, 1ms or more (the range that the sent form can represent).</summary>
    public static bool IsValidWait(TimeSpan wait)
    {
        if (wait == System.Threading.Timeout.InfiniteTimeSpan)
        {
            return true;
        }

        return wait > TimeSpan.Zero
            && wait <= MaxFiniteWait
            && wait.Ticks % TimeSpan.TicksPerMillisecond == 0;
    }

    /// <summary>Whether values are being recorded (value recording is present and on). Sent to the debuggee only in this case.</summary>
    public bool IsTracing => Trace is { Enabled: true };

    /// <summary>Text of the expressions held by value recording (in the order placed). Empty if there is no value recording. To read them together with their extents, use <see cref="TraceIntent.WatchExpressions"/>.</summary>
    public IReadOnlyList<string> Expressions => Trace?.Expressions ?? NoExpressions;

    /// <summary>A row with no value recording, no wait, and no note. Not kept in the ledger (a row that ends up like this after a removal is deleted).</summary>
    public bool IsEmpty => Trace == null && Wait == null && string.IsNullOrEmpty(Note);
}

/// <summary>Value recording of a row (the Tracepoint and the expressions evaluated at that statement).</summary>
/// <param name="Enabled">When off, values are not recorded and the expressions are not sent either (the expressions remain).</param>
/// <param name="WatchExpressions">Watch Expressions evaluated at this statement (in the order placed). The same expression appears only once.</param>
/// <param name="RecordLocals">Whether to summarize and record all Locals of the statement on every hit. If false, only the values of the expressions are recorded (values not captured cannot be seen later).</param>
[DomainRole(DomainRole.ValueObject)]
public sealed record TraceIntent(bool Enabled, IReadOnlyList<WatchExpression> WatchExpressions, bool RecordLocals = true)
{
    /// <summary>Value recording as first placed (on, no expressions).</summary>
    public static readonly TraceIntent On = new(Enabled: true, []);

    /// <summary>Value recording (on) that holds expressions with the default extent, in the order placed.</summary>
    public static TraceIntent Of(params string[] expressions) => new(Enabled: true, [.. expressions.Select(expression => new WatchExpression(expression))]);

    /// <summary>Text of the expressions (in the order placed).</summary>
    public IReadOnlyList<string> Expressions => [.. WatchExpressions.Select(watchExpression => watchExpression.Expression)];
}

/// <summary>One Watch Expression: an expression evaluated on every hit, with the extent of its value and the Step Limit. Within a row, the expression is the key.</summary>
/// <param name="Expression">The expression to evaluate (Trace Value Expression).</param>
/// <param name="Depth">How many levels of members to copy. null means the default (<see cref="DefaultDepth"/>).</param>
/// <param name="Elements">How many elements, from the start, to copy of the sequence the expression points to. null means the default (<see cref="DefaultElements"/>; does not enumerate).</param>
/// <param name="Chars">How many characters to copy of the string or summary of the value the expression points to. null means the default (<see cref="DefaultChars"/>).</param>
/// <param name="Steps">The Step Limit. null means the default (<see cref="DefaultSteps"/>).</param>
/// <remarks>Numbers equal to the default are held as null (<see cref="Normalized"/>). Watch Expressions with the same meaning are equal regardless of how they are written.</remarks>
[DomainRole(DomainRole.ValueObject)]
public sealed record WatchExpression(string Expression, int? Depth = null, int? Elements = null, int? Chars = null, int? Steps = null)
{
    public const int DefaultDepth = 0;
    public const int DefaultElements = 0;
    public const int DefaultChars = 256;
    public const int DefaultSteps = 10_000;

    /// <summary>Whether the extent is the default (summary only).</summary>
    public bool HasDefaultExtent => Normalized() is { Depth: null, Elements: null, Chars: null };

    /// <summary>The form in which numbers equal to the default are null.</summary>
    public WatchExpression Normalized() => this with
    {
        Depth = Depth == DefaultDepth ? null : Depth,
        Elements = Elements == DefaultElements ? null : Elements,
        Chars = Chars == DefaultChars ? null : Chars,
        Steps = Steps == DefaultSteps ? null : Steps,
    };
}

/// <summary>Statement Anchor. Used to check whether the statement at the time the row was placed is the same as the statement with the same number in the current build (Unbound if they differ).</summary>
/// <param name="File">Relative path within the project (the separator is <c>/</c>).</param>
/// <param name="Method">In the form of the Instrumentation Map. Empty for a statement outside any method.</param>
/// <param name="Text">The source text with consecutive whitespace and line breaks collapsed into one space.</param>
/// <param name="Occurrence">Which of the statements with the same source text in the method this is (0-based).</param>
[DomainRole(DomainRole.ValueObject)]
public sealed record StatementAnchor(string File, string Method, string Text, int Occurrence)
{
    /// <summary>Unifies the separator, because the one in the Map is that of the OS it was built on.</summary>
    public static string NormalizeFile(string fileRelativePath) => fileRelativePath.Replace('\\', '/');

    public static string NormalizeText(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }
}

/// <summary>One entry of the `Screenshot` configuration. "Capture the screen of the run that runs this project" (recording.md「外部観測: Screenshot」).</summary>
/// <remarks>
/// Permanent and outside the Observation Sets, one per project (<see cref="AcceptedObservationConfiguration.Screenshots"/>).
/// Does not hold a process id (because an intent outlives an execution; it is resolved from the Run Summary on every capture).
/// </remarks>
/// <param name="ProjectStableKey">A name that designates the run, not a coordinate system (it has no statement). The key of the intent.</param>
/// <param name="LongEdge">Limit of the long edge of one screen image (pixels). null means the default.</param>
[DomainRole(DomainRole.ValueObject)]
public sealed record ScreenshotEntry(
    string ProjectStableKey,
    ScreenshotTargetKind Target,
    WindowSelector? Window = null,
    string? Note = null,
    int? LongEdge = null)
{
    /// <summary>`window` requires a selector, and `process` / `desktop` cannot have one (prevents the capture target from being readable in two ways).</summary>
    public static bool IsValidTarget(ScreenshotTargetKind target, WindowSelector? window)
        => target == ScreenshotTargetKind.Window ? window != null : window == null;
}
