namespace RealtimeDebugger.Observation.Public.ControlApi;

/// <summary>Response of `GET /api/runs/{runId}/projects/{project}/statements`. The result of looking up the Instrumentation Map of the run's build.</summary>
/// <param name="RunId">Named run.</param>
/// <param name="BuildId">Build of the Map looked up. A statementId can change with every build, so look it up again after rebuilding.</param>
/// <param name="ProjectStableKey">Key of that build. null for a project without a key.</param>
/// <param name="Statements">Statements that match the conditions. In order of statementId.</param>
[Governance.ExternalShape]
public sealed record StatementListResponse(
    Guid RunId,
    Guid BuildId,
    string? ProjectStableKey,
    IReadOnlyList<StatementLocationResponse> Statements);

/// <summary>Location of one statement.</summary>
/// <param name="StatementId">Statement number in the Instrumentation Map (the number used in configuration and Inspect).</param>
/// <param name="File">Relative path within the project. The separator is `/` regardless of the OS.</param>
/// <param name="Method">Method name in the Map (in the form `Namespace.Type.Method(int, string)`). Empty for a statement that belongs to no method (top-level statement, initializer).</param>
/// <param name="Span">Range of the code the statement itself executes.</param>
/// <param name="Locals">Locals of the statement (variables that can be recorded when it is hit). Can be used as the starting point of a Watch Expression.</param>
/// <param name="FocusLink">
/// URL that opens this statement in the debugger UI (Focus Link. A live Focus on the build at the time of the lookup). Give it to a person to open.
/// null for a debugger without a UI (<c>--no-ui</c>).
/// </param>
[Governance.ExternalShape]
public sealed record StatementLocationResponse(
    int StatementId,
    string File,
    string Method,
    StatementSpanResponse Span,
    IReadOnlyList<StatementLocalResponse> Locals,
    string? FocusLink);

/// <summary>Range of the code a statement itself executes (lines and columns start from 1).</summary>
/// <param name="StartLine">Start line.</param>
/// <param name="StartColumn">Start column.</param>
/// <param name="EndLine">End line.</param>
/// <param name="EndColumn">End column.</param>
[Governance.ExternalShape]
public sealed record StatementSpanResponse(
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn);

/// <summary>One variable in the Locals of the statement.</summary>
/// <param name="Name">Name of the variable (the name written at the head of a Watch Expression).</param>
/// <param name="StaticType">Static type at the declaration. null for a type that includes a type parameter.</param>
[Governance.ExternalShape]
public sealed record StatementLocalResponse(
    string Name,
    string? StaticType);

/// <summary>Response of `GET /api/runs/{runId}/projects/{project}/statements/{statementId}`. Extracts one statement from the Observation Snapshot of the latest tick.</summary>
/// <param name="RunId">Named run.</param>
/// <param name="BuildId">Build the name resolved to.</param>
/// <param name="ProjectStableKey">Key of that build. null for a project without a key.</param>
/// <param name="Statement">Location of the statement (same form as one item of <see cref="StatementListResponse"/>).</param>
/// <param name="LatestObservedTickSeq">Latest observed tick (tick of the snapshot of <paramref name="Observation"/>).</param>
/// <param name="Observation">Accumulation of this statement up to that tick (same form as one item of statements in snapshot).</param>
[Governance.ExternalShape]
public sealed record StatementLatestResponse(
    Guid RunId,
    Guid BuildId,
    string? ProjectStableKey,
    StatementLocationResponse Statement,
    ulong LatestObservedTickSeq,
    StatementObservationResponse Observation);
