using RealtimeDebugger.Observation.Public.ObservationConfiguration;

namespace RealtimeDebugger.Observation.Public.ControlApi;

/// <summary>Response of `GET /api/config/observation`. The current intent (the current set, the JSON form of each Observation Set, `Screenshot`) and Revision, the latest Binding / Applied Reports for the connected builds, and the persistence state.</summary>
/// <remarks>HTTP mapping of <see cref="ObservationConfigurationView"/>. The intent is returned not as Domain types but in the same JSON form as the body of the Control API (<see cref="ObservationSetDocument"/>).</remarks>
/// <param name="Revision">Revision of the current configuration (one for the whole configuration. Monotonically increasing).</param>
/// <param name="CurrentSet">Id of the current set. Only rows of this set are in effect (sent to the debuggee).</param>
/// <param name="Sets">Current Observation Sets (id → set). Empty sections, omitted in the file, appear here as null.</param>
/// <param name="Screenshots">Project Key → intent to capture the screen (permanent, outside the Observation Sets). Empty if none.</param>
/// <param name="BindingReports">Latest binding per connected build and per configuration kind. Contains only the rows to send in the current set.</param>
/// <param name="AppliedReports">Latest Applied Report per run × build. If `revision` is at or above the revision in the reply to a configuration operation, that configuration is in effect in that build.</param>
/// <param name="Persistence">Folder that holds the configuration files, and the most recent read / write failure.</param>
[Governance.ExternalShape]
public sealed record ObservationConfigurationResponse(
    long Revision,
    string CurrentSet,
    IReadOnlyDictionary<string, ObservationSetDocument> Sets,
    IReadOnlyDictionary<string, ScreenshotDocument> Screenshots,
    IReadOnlyList<ObservationConfigurationBindingReport> BindingReports,
    IReadOnlyList<ObservationConfigurationAppliedReport> AppliedReports,
    ObservationConfigurationPersistenceState Persistence);

/// <summary>Body of `PUT /api/config/observation/current-set`.</summary>
/// <param name="SetId">Id of the Observation Set to make the current set. Required. <c>entryNotFound</c> for a set that does not exist.</param>
[Governance.ExternalShape]
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record CurrentSetRequest(string? SetId);

/// <summary>
/// Body of a 400 when the form of the request is broken (invalid JSON, missing required field, id mismatch between URL and body), and
/// of a 404 when the named run / project does not exist or an endpoint not under `/api/` is called.
/// </summary>
/// <param name="Error">What was invalid (an English sentence for people and AI to read).</param>
[Governance.ExternalShape]
public sealed record ControlApiErrorResponse(string Error);

/// <summary>The Key in `{project}` matched 2 or more builds in the run (409). Name it again with one of the candidate BuildIds.</summary>
/// <param name="Error">The Key that matched and the reason (an English sentence).</param>
/// <param name="CandidateBuildIds">Builds that matched the Key. Name it again with one of them.</param>
[Governance.ExternalShape]
public sealed record ProjectAmbiguousResponse(string Error, IReadOnlyList<Guid> CandidateBuildIds);
