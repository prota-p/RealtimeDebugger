using RealtimeDebugger.Observation.Domain.Models.Processes;

namespace RealtimeDebugger.Observation.Application;

/// <summary>Result of resolving what was named from outside (run id + BuildId or ProjectStableKey) to the identity of the Execution Facts (run × BuildId).</summary>
/// <remarks>The read ports of the Control API and Inspect use this same resolution (<see cref="DebuggerRuntimeOrchestrator.ResolveProject"/>).</remarks>
internal readonly record struct ProjectResolution(
    ProjectResolutionStatus Status,
    ObservedProject? Project,
    IReadOnlyList<Guid> CandidateBuildIds)
{
    public static ProjectResolution Resolve(ObservedProcess? process, string projectSpecifier)
    {
        if (process == null)
        {
            return new(ProjectResolutionStatus.RunNotFound, null, []);
        }

        var projects = process.FindProjects(projectSpecifier);
        return projects.Count switch
        {
            0 => new(ProjectResolutionStatus.ProjectNotFound, null, []),
            1 => new(ProjectResolutionStatus.Found, projects[0], []),
            _ => new(ProjectResolutionStatus.Ambiguous, null, [.. projects.Select(project => project.BuildId)]),
        };
    }
}

internal enum ProjectResolutionStatus
{
    Found,
    RunNotFound,
    ProjectNotFound,

    /// <summary>Two or more builds matched the Key (a plugin was reloaded within one launch). Returns the candidates without choosing.</summary>
    Ambiguous,
}
