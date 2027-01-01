using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using RealtimeDebugger.Observation.Application;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Application.Statements;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ControlApi;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Infrastructure.ControlApi;

/// <summary>Thinly maps the HTTP/JSON of the Control API to the orchestrator operations equivalent to the DebuggerHost contract.</summary>
/// <param name="uiUrl">URL of the debugger's UI. The base of the Focus Links returned by the statement lookup; null if there is no UI.</param>
/// <remarks>
/// Input validation of configuration is left to the orchestrator (Acceptance Result); this checks only the JSON shape (required fields, ids matching between URL and body).
/// HTTP status of an Acceptance Result: accepted = 200; the named Observation Set, row, or `Screenshot` is absent = 404; other rejections = 400. The body is always the Acceptance Result.
/// `{project}` in the Read Ports of observed facts is a BuildId or a ProjectStableKey (a name), resolved to the identity (run × BuildId) by <see cref="DebuggerRuntimeOrchestrator.ResolveProject"/>.
/// 404 if the run or project is absent, 409 (with candidate BuildIds) if two or more builds match the Key. Configuration endpoints are under an Observation Set (`{setId}`), and a row's `{projectStableKey}` names configuration, so Key only.
/// </remarks>
internal sealed class ControlApiEndpointHandler(DebuggerRuntimeOrchestrator controlApi, string? uiUrl)
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/runs", GetRuns);
        endpoints.MapGet("/api/runs/{runId}/projects/{project}/records", (Delegate)GetRecords);
        endpoints.MapGet("/api/runs/{runId}/projects/{project}/snapshot", (Delegate)GetSnapshot);
        endpoints.MapGet("/api/runs/{runId}/projects/{project}/statements", (Delegate)GetStatements);
        endpoints.MapGet("/api/runs/{runId}/projects/{project}/statements/{statementId}", (Delegate)GetStatementLatest);
        endpoints.MapPost("/api/inspect", (Delegate)InspectAsync);
        endpoints.MapPost("/api/freeze", (Delegate)FreezeAsync);
        endpoints.MapGet("/api/notices", (Delegate)GetNotices);
        endpoints.MapGet("/api/windows", GetWindows);
        endpoints.MapGet("/api/recordings", GetRecordings);
        endpoints.MapPost("/api/shutdown", (Delegate)ShutdownAsync);

        endpoints.MapGet("/api/config/observation", GetObservationConfiguration);
        endpoints.MapPut("/api/config/observation/sets/{setId}", (Delegate)PutSetAsync);
        endpoints.MapDelete("/api/config/observation/sets/{setId}", (Delegate)DeleteSetAsync);
        endpoints.MapPut("/api/config/observation/current-set", (Delegate)PutCurrentSetAsync);
        endpoints.MapPut("/api/config/observation/sets/{setId}/rows/{projectStableKey}/{statementId}", (Delegate)PutRowAsync);
        endpoints.MapDelete("/api/config/observation/sets/{setId}/rows/{projectStableKey}/{statementId}", (Delegate)DeleteRowAsync);
        endpoints.MapPut("/api/config/observation/screenshots/{projectStableKey}", (Delegate)PutScreenshotAsync);
        endpoints.MapDelete("/api/config/observation/screenshots/{projectStableKey}", (Delegate)DeleteScreenshotAsync);

        // Endpoints that match none of the above (from old instructions, or typos). With a 404 without a body, the reader could not tell a wrong endpoint from an absent run.
        endpoints.Map("/api/{**rest}", UnknownEndpoint);
    }

    private static IResult UnknownEndpoint(HttpContext context)
        => Json(
            new ControlApiErrorResponse(
                $"no such endpoint: {context.Request.Method} {context.Request.Path}. The current endpoints are in .rtd/SKILL.md, which this debugger rewrites at startup."),
            StatusCodes.Status404NotFound);

    private IResult GetWindows() => Json(new WindowListResponse(controlApi.ListWindows(), controlApi.ScreenshotCaptureAvailability));

    private IResult GetRecordings() => Json(new RecordingListResponse(
    [
        .. controlApi.ListOpenedRecordingReadReports().Select(recording => new OpenedRecordingReadReport(
            recording.RecordingId,
            [
                .. recording.Runs.Select(run => new OpenedRecordingRunReadReport(
                    run.Run.RunId,
                    [.. run.Projects.Select(project => new OpenedRecordingProjectReadReport(project.BuildId, project.ProjectName, project.Status, project.MapState, project.UnreadableLines))],
                    new OpenedRecordingExecutionNodesReadReport(run.Run.ExecutionNodesStatus, run.Run.ExecutionNodesUnreadableLines))),
            ])),
    ]));

    private IResult GetRuns()
    {
        var runs = controlApi.GetProcesses()
            .OrderBy(process => process.RunStartedAt)
            .ThenBy(process => process.RunId)
            .Select(ToRunSummary)
            .ToArray();

        return Json(new RunListResponse(runs));
    }

    private IResult GetRecords(HttpContext context, Guid runId, string project)
    {
        if (!TryReadRange(context, out var fromTickSeq, out var toTickSeq, out var error))
        {
            return BadRequest(error);
        }

        if (!TryResolve(runId, project, out var resolved, out var failure))
        {
            return failure;
        }

        var records = controlApi.CaptureObservationRecords(runId, resolved.BuildId, fromTickSeq, toTickSeq);
        if (records == null)
        {
            return NotFound(runId, project);
        }

        var (activity, trace) = records.Value;

        return Json(new LiveRecordsResponse(
            runId,
            resolved.BuildId,
            KeyOf(resolved),
            new LiveActivityRecordsResponse(
                activity.RequestedFromTickSeq,
                activity.RequestedToTickSeq,
                activity.RetainedFromTickSeq,
                activity.LatestObservedTickSeq,
                activity.IsHeadTruncated,
                activity.IsTailPending,
                [.. activity.Diffs.Select(ToResponse)]),
            new LiveTraceRecordsResponse(
                trace.RequestedFromTickSeq,
                trace.RequestedToTickSeq,
                trace.RetainedFromTickSeq,
                trace.LatestObservedTickSeq,
                trace.IsHeadTruncated,
                trace.IsTailPending,
                [.. trace.Records.Select(ToResponse)],
                CollectExecutionNodes(runId, trace.Records.SelectMany(NodeIdsOf)))));
    }

    private IResult GetSnapshot(HttpContext context, Guid runId, string project)
    {
        if (!TryReadTick(context, "tick", out var tickSeq))
        {
            return BadRequest("query parameter 'tick' must be an unsigned integer");
        }

        if (!TryResolve(runId, project, out var resolved, out var failure))
        {
            return failure;
        }

        var capture = controlApi.CaptureObservationSnapshotWithBoundary(runId, resolved.BuildId, tickSeq);
        if (capture == null)
        {
            return NotFound(runId, project);
        }

        var (retainedFromTickSeq, latestObservedTickSeq, snapshot) = capture.Value;
        return Json(new LiveSnapshotResponse(
            runId,
            resolved.BuildId,
            KeyOf(resolved),
            tickSeq,
            retainedFromTickSeq,
            latestObservedTickSeq,
            tickSeq < retainedFromTickSeq,
            tickSeq > latestObservedTickSeq,
            snapshot == null ? null : ToResponse(runId, snapshot)));
    }

    private IResult GetStatements(HttpContext context, Guid runId, string project)
    {
        var file = NullIfBlank(context.Request.Query["file"].ToString());
        var method = NullIfBlank(context.Request.Query["method"].ToString());
        if (file == null && method == null)
        {
            return BadRequest("query parameter 'file' or 'method' is required");
        }

        LineRange? lines = null;
        var lineText = context.Request.Query["line"].ToString();
        if (lineText.Length > 0)
        {
            if (!StatementLookup.TryParseLines(lineText, out var parsedLines))
            {
                return BadRequest("query parameter 'line' must be a positive integer or a range like '40-45'");
            }

            lines = parsedLines;
        }

        if (!TryResolve(runId, project, out var resolved, out var failure))
        {
            return failure;
        }

        if (resolved.InstrumentationMap is not { } map)
        {
            return NotFound(runId, project);
        }

        var statements = StatementLookup.Find(map, file, lines, method)
            .Select(statementId => ToLocation(runId, resolved.BuildId, map, statementId))
            .ToArray();
        return Json(new StatementListResponse(runId, resolved.BuildId, KeyOf(resolved), statements));
    }

    private IResult GetStatementLatest(Guid runId, string project, int statementId)
    {
        if (!TryResolve(runId, project, out var resolved, out var failure))
        {
            return failure;
        }

        if (resolved.InstrumentationMap is not { } map)
        {
            return NotFound(runId, project);
        }

        if (statementId < 0 || statementId >= map.StatementMappings.Count)
        {
            return Json(
                new ControlApiErrorResponse($"statement {statementId} is not in build '{resolved.BuildId}'"),
                StatusCodes.Status404NotFound);
        }

        // Naming a tick after the latest one returns the current accumulation as is (ProjectFlightRecorder.CaptureSnapshot).
        var capture = controlApi.CaptureObservationSnapshotWithBoundary(runId, resolved.BuildId, ulong.MaxValue);
        if (capture?.Snapshot is not { } snapshot || statementId >= snapshot.StatementCount)
        {
            return NotFound(runId, project);
        }

        var latestTrace = snapshot.LatestTraceOf(statementId);
        var observation = new StatementObservationResponse(
            statementId,
            snapshot.LastHitSeqOf(statementId),
            snapshot.LatestTraceStatusOf(statementId),
            latestTrace == null ? null : new RecordedTraceValueResponse(latestTrace.TickSeq, latestTrace.Hit));
        return Json(new StatementLatestResponse(
            runId,
            resolved.BuildId,
            KeyOf(resolved),
            ToLocation(runId, resolved.BuildId, map, statementId),
            capture.Value.LatestObservedTickSeq,
            observation));
    }

    private StatementLocationResponse ToLocation(Guid runId, Guid buildId, ProjectInstrumentationMap map, int statementId)
    {
        var statement = map.StatementMappings[statementId];
        var span = statement.Span;
        return new StatementLocationResponse(
            statementId,
            StatementLookup.NormalizePath(map.FileMappings[statement.FileId].FileRelativePath),
            StatementLookup.MethodNameOf(map, statement),
            new StatementSpanResponse(span.StartLine, span.StartColumn, span.EndLine, span.EndColumn),
            [.. statement.Locals.Select(variable => new StatementLocalResponse(
                variable.Name,
                variable.StaticTypeId is { } typeId && typeId >= 0 && typeId < map.StaticTypes.Count ? map.StaticTypes[typeId] : null))],
            StatementLookup.FocusLinkOf(uiUrl, runId, buildId, map, statementId));
    }

    private async Task<IResult> InspectAsync(HttpContext context)
    {
        var (isValidJson, request, _) = await ReadRequestAsync<InspectCommandRequest>(context).ConfigureAwait(false);
        if (!isValidJson || request == null || !IsValid(request))
        {
            return Results.BadRequest();
        }

        // Even when the designation cannot be resolved (the run or project is absent), the body is returned in the form of an Inspect response (Status is the reason).
        var resolution = controlApi.ResolveProject(request.RunId, request.Project);
        if (resolution.Status == ProjectResolutionStatus.Ambiguous)
        {
            return Ambiguous(request.Project, resolution.CandidateBuildIds);
        }

        var response = resolution.Project is { } resolved
            ? await controlApi.InspectTraceValueAsync(
                request.RunId,
                resolved.BuildId,
                request.StatementId,
                request.Expression,
                request.Extent,
                request.Steps,
                context.RequestAborted).ConfigureAwait(false)
            : controlApi.InspectResolutionFailure(resolution.Status, request.RunId, request.StatementId, request.Expression);

        var statusCode = response.Status is InspectResponseStatus.RunNotFound or InspectResponseStatus.ProjectNotFound
            ? StatusCodes.Status404NotFound
            : StatusCodes.Status200OK;
        return Json(response, statusCode);
    }

    private async Task<IResult> FreezeAsync(HttpContext context)
    {
        var (isValidJson, request, bodyError) = await ReadRequestAsync<FreezeCommandRequest>(context).ConfigureAwait(false);
        if (!isValidJson || request == null)
        {
            return BadBody("a freeze request object", bodyError);
        }

        var result = await controlApi.FreezeAsync(request.Note, context.RequestAborted).ConfigureAwait(false);
        var response = result == null
            ? new FreezeCommandResponse(FreezeCommandStatus.OutputUnavailable, null, null)
            : new FreezeCommandResponse(
                FreezeCommandStatus.Success,
                result.Summary.RecordingId,
                result.RecordingDirectory,
                [.. result.Summary.Runs.SelectMany(run => run.NotFrozen.Select(project => new FreezeNotFrozenProject(run.RunId, project.BuildId, project.ProjectName, project.Reason)))]);
        return Json(response);
    }

    private async Task<IResult> ShutdownAsync(HttpContext context)
    {
        // A POST without a body can arrive from a page of another site without a preflight, so close that by requiring a JSON body (`{}`).
        var (isValidJson, request, bodyError) = await ReadRequestAsync<JsonObject>(context).ConfigureAwait(false);
        if (!isValidJson || request == null)
        {
            return BadBody("a JSON object ({})", bodyError);
        }

        if (!controlApi.AcceptsShutdownRequest)
        {
            return Json(new ControlApiErrorResponse("this host does not stop on request"), StatusCodes.Status501NotImplemented);
        }

        // Start stopping only after the response has been returned (stopping first would cut the connection before the response arrives).
        context.Response.OnCompleted(() =>
        {
            controlApi.RequestShutdown("the Control API");
            return Task.CompletedTask;
        });
        return Results.StatusCode(StatusCodes.Status202Accepted);
    }

    private IResult GetNotices(HttpContext context)
    {
        var after = context.Request.Query["after"].ToString();
        long afterSequence = 0;
        if (after.Length > 0 && !long.TryParse(after, out afterSequence))
        {
            return BadRequest("query parameter 'after' must be an integer");
        }

        return Json(new NoticeListResponse(controlApi.GetNotices(afterSequence)));
    }

    private static readonly IReadOnlyDictionary<string, ScreenshotDocument> NoScreenshots = new Dictionary<string, ScreenshotDocument>();

    private IResult GetObservationConfiguration()
    {
        var view = controlApi.GetObservationConfiguration();
        var sets = view.Snapshot.Accepted.Sets
            .ToDictionary(pair => pair.Key, pair => ObservationConfigurationDocumentMapper.ToDocument(pair.Value), StringComparer.Ordinal);
        return Json(new ObservationConfigurationResponse(
            view.Snapshot.Revision,
            view.Snapshot.Accepted.CurrentSetId,
            sets,
            ObservationConfigurationDocumentMapper.ToDocuments(view.Snapshot.Accepted.Screenshots) ?? NoScreenshots,
            view.BindingReports,
            view.AppliedReports,
            view.Persistence));
    }

    private async Task<IResult> PutSetAsync(HttpContext context, string setId)
    {
        var (isValidJson, document, bodyError) = await ReadRequestAsync<ObservationSetDocument>(context).ConfigureAwait(false);
        if (!isValidJson || document == null)
        {
            return BadBody("an observation set object", bodyError);
        }

        if (!ObservationConfigurationDocumentMapper.TryToSet(setId, document, out var set, out var error))
        {
            return BadRequest(error);
        }

        return Acceptance(await controlApi.PutObservationSetAsync(set, context.RequestAborted).ConfigureAwait(false));
    }

    private async Task<IResult> DeleteSetAsync(HttpContext context, string setId)
        => Acceptance(await controlApi.RemoveObservationSetAsync(setId, context.RequestAborted).ConfigureAwait(false));

    private async Task<IResult> PutCurrentSetAsync(HttpContext context)
    {
        var (isValidJson, request, bodyError) = await ReadRequestAsync<CurrentSetRequest>(context).ConfigureAwait(false);
        if (!isValidJson || request?.SetId is not { } setId)
        {
            return BadBody("an object with a string 'setId'", bodyError);
        }

        return Acceptance(await controlApi.SetCurrentObservationSetAsync(setId, context.RequestAborted).ConfigureAwait(false));
    }

    private async Task<IResult> PutRowAsync(HttpContext context, string setId, string projectStableKey, string statementId)
    {
        projectStableKey = DecodeProjectStableKey(projectStableKey);
        if (!int.TryParse(statementId, out var statement))
        {
            return BadRequest("statementId in the URL must be an integer");
        }

        var (isValidJson, document, bodyError) = await ReadRequestAsync<ObservationSetRowDocument>(context).ConfigureAwait(false);
        if (!isValidJson || document == null)
        {
            return BadBody("a row object", bodyError);
        }

        // project and statementId in the body may be omitted. If written, they must match the URL (never silently rewrite another row).
        if ((document.Project != null && document.Project != projectStableKey) || (document.StatementId != null && document.StatementId != statement))
        {
            return BadRequest($"project and statementId in the request body do not match the URL ('{projectStableKey}', {statement})");
        }

        var location = ObservationConfigurationValidator.RowLocation(setId, projectStableKey, statement);
        if (!ObservationConfigurationDocumentMapper.TryToRow(projectStableKey, statement, document, location, out var row, out var error))
        {
            return BadRequest(error);
        }

        return Acceptance(await controlApi.PutObservationSetRowAsync(setId, row, context.RequestAborted).ConfigureAwait(false));
    }

    private async Task<IResult> DeleteRowAsync(HttpContext context, string setId, string projectStableKey, string statementId)
        => int.TryParse(statementId, out var statement)
            ? Acceptance(await controlApi.RemoveObservationSetRowAsync(setId, DecodeProjectStableKey(projectStableKey), statement, context.RequestAborted).ConfigureAwait(false))
            : BadRequest("statementId in the URL must be an integer");

    private async Task<IResult> PutScreenshotAsync(HttpContext context, string projectStableKey)
    {
        projectStableKey = DecodeProjectStableKey(projectStableKey);
        var (isValidJson, document, bodyError) = await ReadRequestAsync<ScreenshotDocument>(context).ConfigureAwait(false);
        if (!isValidJson || document == null)
        {
            return BadBody("a screenshot object", bodyError);
        }

        if (!ObservationConfigurationDocumentMapper.TryToScreenshot(projectStableKey, document, ObservationConfigurationValidator.ScreenshotLocation(projectStableKey), out var entry, out var error))
        {
            return BadRequest(error);
        }

        return Acceptance(await controlApi.PutScreenshotAsync(entry, context.RequestAborted).ConfigureAwait(false));
    }

    private async Task<IResult> DeleteScreenshotAsync(HttpContext context, string projectStableKey)
        => Acceptance(await controlApi.RemoveScreenshotAsync(DecodeProjectStableKey(projectStableKey), context.RequestAborted).ConfigureAwait(false));

    /// <summary>The project key in a URL contains `/`, so it is carried in one segment by percent-encoding (`%2F`). Routing does not decode `%2F`, so it is restored here.</summary>
    private static string DecodeProjectStableKey(string routeValue) => Uri.UnescapeDataString(routeValue);

    /// <summary>Resolves `{project}` of a Read Port (a BuildId or a Key) to a build in the run. If it cannot be resolved, returns a 404 or 409 response. A Key is carried in one segment with `%2F`, as in the configuration endpoints.</summary>
    private bool TryResolve(
        Guid runId,
        string routeValue,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ObservedProject? project,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out IResult? failure)
    {
        var specifier = Uri.UnescapeDataString(routeValue);
        var resolution = controlApi.ResolveProject(runId, specifier);
        project = resolution.Project;
        failure = resolution.Status switch
        {
            ProjectResolutionStatus.Found => null,
            ProjectResolutionStatus.Ambiguous => Ambiguous(specifier, resolution.CandidateBuildIds),
            _ => NotFound(runId, specifier),
        };
        return failure == null;
    }

    /// <summary>Name put in responses. null for a project without a key.</summary>
    private static string? KeyOf(ObservedProject project) => NullIfEmpty(project.ProjectStableKey);

    private static IResult Ambiguous(string specifier, IReadOnlyList<Guid> candidateBuildIds)
        => Json(
            new ProjectAmbiguousResponse(
                $"project '{specifier}' matches {candidateBuildIds.Count} builds in this run; specify one of the build ids",
                candidateBuildIds),
            StatusCodes.Status409Conflict);

    private static IResult Acceptance(ObservationConfigurationAcceptance acceptance)
    {
        var statusCode = acceptance.IsAccepted
            ? StatusCodes.Status200OK
            : acceptance.ValidationErrors.Any(error => error.Kind == ObservationConfigurationValidationErrorKind.EntryNotFound)
                ? StatusCodes.Status404NotFound
                : StatusCodes.Status400BadRequest;
        return Json(acceptance, statusCode);
    }

    private static IResult BadRequest(string error)
        => Json(new ControlApiErrorResponse(error), StatusCodes.Status400BadRequest);

    // The reason a body could not be read may be not only a wrong shape but also the character encoding (non-ASCII sent from a Windows shell is not UTF-8), so state both.
    private static IResult BadBody(string expected, string? detail)
        => BadRequest($"request body must be {expected}, as JSON encoded in UTF-8{(detail is null ? string.Empty : $" ({detail})")}");

    private static IResult NotFound(Guid runId, string project)
        => Json(
            new ControlApiErrorResponse($"run '{runId}' or project '{project}' was not found"),
            StatusCodes.Status404NotFound);

    private static bool TryReadRange(HttpContext context, out ulong fromTickSeq, out ulong toTickSeq, out string error)
    {
        var hasFrom = TryReadTick(context, "from", out fromTickSeq);
        var hasTo = TryReadTick(context, "to", out toTickSeq);
        if (!hasFrom || !hasTo)
        {
            error = "query parameters 'from' and 'to' must be unsigned integers";
            return false;
        }

        if (fromTickSeq > toTickSeq)
        {
            error = "query parameter 'from' must be less than or equal to 'to'";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadTick(HttpContext context, string name, out ulong tickSeq)
        => ulong.TryParse(context.Request.Query[name].ToString(), out tickSeq);

    private static ActivityRecordResponse ToResponse(ActivityDiff diff)
        => new(diff.TickSeq, diff.TickAt, diff.ExecutedBitWords);

    /// <summary>Nodes that can be reached by following the parents from the nodes pointed to by the trace events (hits, waits) and held put in the response (from the run's table; in number order).</summary>
    private IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(Guid runId, IEnumerable<long> nodeIds)
        => controlApi.GetExecutionNodes(runId)?.CollectWithAncestors(nodeIds) ?? [];

    /// <summary>Numbers of the nodes pointed to by the trace events (hits and waits) of the tick and by the threads of the changed list.</summary>
    private static IEnumerable<long> NodeIdsOf(TraceTickRecord record)
        => record.Events.Select(traceEvent => traceEvent.ExecutionNodeId)
            .Concat(record.Held?.Values.SelectMany(held => held.Threads).Select(thread => thread.ExecutionNodeId) ?? []);

    private static TraceRecordResponse ToResponse(TraceTickRecord record)
        => new(record.TickSeq, record.TickAt, record.Events, record.Losses, record.Held?.Values.OrderBy(held => held.StatementId).ToArray(), record.CurrentSet);

    private ObservationSnapshotResponse ToResponse(Guid runId, ObservationSnapshot snapshot)
    {
        var statements = new StatementObservationResponse[snapshot.StatementCount];
        for (var statementId = 0; statementId < statements.Length; statementId++)
        {
            var latestTrace = snapshot.LatestTraceOf(statementId);
            statements[statementId] = new StatementObservationResponse(
                statementId,
                snapshot.LastHitSeqOf(statementId),
                snapshot.LatestTraceStatusOf(statementId),
                latestTrace == null ? null : new RecordedTraceValueResponse(latestTrace.TickSeq, latestTrace.Hit));
        }

        return new ObservationSnapshotResponse(
            snapshot.TickSeq,
            snapshot.TraceUnknownRange,
            statements,
            [.. snapshot.Held.Values.OrderBy(entry => entry.StatementId)],
            [.. snapshot.Waited.Values.OrderBy(entry => entry.StatementId)],
            snapshot.CurrentSet,
            snapshot.Activity == null ? null : ToResponse(snapshot.Activity),
            snapshot.Trace == null ? null : ToResponse(snapshot.Trace),
            CollectExecutionNodes(
                runId,
                statements.Where(statement => statement.LatestTrace != null).Select(statement => statement.LatestTrace!.Hit.ExecutionNodeId)
                    .Concat(snapshot.Trace == null ? [] : NodeIdsOf(snapshot.Trace))
                    .Concat(snapshot.Held.Values.SelectMany(held => held.Threads).Select(thread => thread.ExecutionNodeId))));
    }

    private static bool IsValid(InspectCommandRequest request)
        => request.RunId != Guid.Empty
           && !string.IsNullOrWhiteSpace(request.Project)
           && request.StatementId >= 0
           && !string.IsNullOrWhiteSpace(request.Expression)
           && (request.Extent == null || request.Extent.IsValid())
           && InspectCommandRequest.IsValidSteps(request.Steps);

    private static RunSummary ToRunSummary(ObservedProcess process)
    {
        var projects = process.Projects.Values
            .OrderBy(project => project.ProjectStableKey, StringComparer.Ordinal)
            .ThenBy(project => project.BuildId)
            .Select(project => new ProjectSummary(
                project.ProjectName,
                NullIfEmpty(project.ProjectStableKey),
                project.BuildId,
                project.BuildSnapshot,
                project.SourceDrift?.Drifts))
            .ToArray();

        return new RunSummary(
            process.RunId,
            process.ProcessId,
            process.ProcessName,
            process.RunStartedAt,
            process.MachineName,
            NullIfEmpty(process.UserLabel),
            NullIfEmpty(process.EntryAssemblyName),
            projects,
            [.. process.Unrecorded.Select(unrecorded => new UnrecordedObservationSummary(
                unrecorded.Reason,
                unrecorded.BuildId,
                unrecorded.ProjectName,
                unrecorded.FirstTickSeq))],
            process.CaptureUsage());
    }

    private static async Task<(bool IsValidJson, T? Request, string? Error)> ReadRequestAsync<T>(HttpContext context)
        where T : class
    {
        try
        {
            var request = await context.Request.ReadFromJsonAsync<T>(ControlApiJson.Options, context.RequestAborted).ConfigureAwait(false);
            return (true, request, null);
        }
        catch (JsonException ex)
        {
            // Return only the location as the reason (the exception text contains .NET type names). Unknown fields also come here (the type of the body rejects them).
            return (false, null, string.IsNullOrEmpty(ex.Path) || ex.Path == "$" ? null : $"unknown or malformed field at {ex.Path}");
        }
        catch (NotSupportedException)
        {
            return (false, null, null);
        }
        catch (InvalidOperationException)
        {
            return (false, null, null);
        }
    }

    private static IResult Json<T>(T value, int statusCode = StatusCodes.Status200OK)
        => Results.Json(value, ControlApiJson.Options, statusCode: statusCode);

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private static string? NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
