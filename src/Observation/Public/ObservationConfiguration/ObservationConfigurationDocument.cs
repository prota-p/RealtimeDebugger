using System.Text.Json;

namespace RealtimeDebugger.Observation.Public.ObservationConfiguration;

/// <summary>JSON form of an Observation Set (shared by the set file `config/observation/sets/&lt;id&gt;.json` and the body of the Control API). The file name and the URL hold the id.</summary>
/// <remarks>
/// Required fields are also nullable so that the reading side can detect missing ones (a missing field is rejected with its location).
/// When written, rows stay in the order they were placed, and empty sections are omitted as null.
/// </remarks>
/// <param name="Name">Name for people to read. Same as the id if omitted.</param>
/// <param name="Note">Note for people (the debugger does not read it).</param>
/// <param name="Rows">Rows placed on statements. Only rows of the current set are in effect (sent to the debuggee).</param>
[Governance.ExternalShape]
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ObservationSetDocument(
    string? Name = null,
    string? Note = null,
    IReadOnlyList<ObservationSetRowDocument>? Rows = null);

/// <summary>JSON form of one row of an Observation Set. What is placed on one statement. At least one of <c>trace</c>, <c>wait</c> and <c>note</c> is required.</summary>
/// <param name="Project">Key of the project the statement is in. In the per-row Control API the URL holds it, and it can be omitted in the body.</param>
/// <param name="StatementId">Statement number in the Instrumentation Map. Can be omitted if the URL holds it.</param>
/// <param name="Trace">Value recording. If omitted, values of this statement are not recorded.</param>
/// <param name="Wait">Wait. If omitted, this statement does not wait. When removed (placed again without the field), waiting threads resume.</param>
/// <param name="Note">Note for people.</param>
/// <param name="Anchor">Statement Anchor. May be omitted when placing through the Control API (added from a connected build). Required in the file.</param>
[Governance.ExternalShape]
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ObservationSetRowDocument(
    string? Project = null,
    int? StatementId = null,
    TraceDocument? Trace = null,
    WaitDocument? Wait = null,
    string? Note = null,
    StatementAnchorDocument? Anchor = null);

/// <summary>JSON form of the value recording of a row.</summary>
/// <param name="Enabled">Whether to record values. Recorded if omitted. Off (<c>false</c>) neither records values nor sends the expressions (the expressions remain).</param>
/// <param name="Expressions">Watch Expressions evaluated at this statement (in the order placed). The same expression appears once. Values appear in the hit as variables named by the expression.</param>
/// <param name="Locals">Whether to summarize and record all Locals on each hit. Recorded if omitted. If <c>false</c>, only expression values are recorded and the hit has <c>localsNotRecorded</c>.</param>
[Governance.ExternalShape]
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record TraceDocument(
    bool? Enabled = null,
    IReadOnlyList<WatchExpressionDocument>? Expressions = null,
    bool? Locals = null);

/// <summary>JSON form of one Watch Expression. The field names and ranges are the same as the Inspect request (<see cref="ControlApi.InspectCommandRequest"/>); only the extent when omitted differs.</summary>
/// <param name="Expression">Expression evaluated on each hit. A subset of C#, with type names written from the namespace. Required.</param>
/// <param name="Extent">How much of the value to copy. If omitted, summary only (<c>depth</c> 0, <c>elements</c> 0, <c>chars</c> 256). A number out of range is rejected.</param>
/// <param name="Steps">Step limit (1 to 1000000). 10000 if omitted.</param>
/// <remarks>
/// On each hit, members and elements are read only as far as written in <c>extent</c>. If <c>elements</c> is written, a sequence without a count (an iterator, a LINQ result) is also enumerated on each hit.
/// When written, numbers equal to the default and an <c>extent</c> that became empty are omitted.
/// </remarks>
[Governance.ExternalShape]
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record WatchExpressionDocument(
    string? Expression = null,
    Inspect.TraceValueExtent? Extent = null,
    int? Steps = null);

/// <summary>JSON form of the wait of a row.</summary>
/// <param name="Ms">How long to wait. A finite wait (integer milliseconds, 1 or more) or the string <c>"infinite"</c> (held indefinitely. Resumes when removed). Required.</param>
[Governance.ExternalShape]
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record WaitDocument(JsonElement? Ms = null);

/// <summary>JSON form of the Statement Anchor. If any of these does not match the statement with the same number in the current build, the row becomes Unbound.</summary>
/// <param name="File">Relative path within the project (the separator is <c>/</c>).</param>
/// <param name="Method">Method name (in the form of the Instrumentation Map). Empty for a statement outside a method.</param>
/// <param name="Text">Text of the statement. Consecutive whitespace and line breaks are made one space.</param>
/// <param name="Occurrence">Which one it is among the statements with the same text in the method (from 0).</param>
[Governance.ExternalShape]
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record StatementAnchorDocument(
    string? File,
    string? Method,
    string? Text,
    int? Occurrence);

/// <summary>JSON form of one `Screenshot`. Permanent, outside the Observation Sets, and keyed by the project Key (one per project. Captures the screen of the run that is running the project).</summary>
/// <param name="Target">Kind of target. <c>"process"</c> (window of the process that runs the project) / <c>"window"</c> (a window that matches <paramref name="Window"/>) / <c>"desktop"</c>.</param>
/// <param name="Window">Window selector. Present only when <paramref name="Target"/> is <c>"window"</c>.</param>
/// <param name="Note">Note for people.</param>
/// <param name="LongEdge">Limit on the long edge of one screen image (pixels. 160 to 3840). 1280 if omitted. Never made larger than the original window. If coarse is fine, a smaller value makes the disk usage and Recordings lighter.</param>
[Governance.ExternalShape]
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ScreenshotDocument(
    string? Target,
    WindowSelectorDocument? Window = null,
    string? Note = null,
    int? LongEdge = null);

/// <summary>JSON form of the `Window Selector`.</summary>
/// <param name="TitleContains">Partial match on the window title (case-insensitive). Required.</param>
/// <param name="ProcessName">Narrows by a match on the process name (without extension. Case-insensitive). Optional.</param>
[Governance.ExternalShape]
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record WindowSelectorDocument(
    string? TitleContains,
    string? ProcessName = null);
