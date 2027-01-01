using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Tracks project state in the debuggee process. Element = ProjectRuntimeState. The key is BuildId (the only id that points to a project, both within the process and on the wire).</summary>
[DomainRole(DomainRole.Repository)]
internal sealed class ProjectRuntimeRepository
{
    private readonly ConcurrentDictionary<Guid, ProjectRuntimeState> _projects = new ConcurrentDictionary<Guid, ProjectRuntimeState>();

    public ProjectRuntimeState Register(ProjectRuntimeState state)
    {
        if (state == null)
            throw new ArgumentNullException(nameof(state));

        var buildId = state.BuildId;

        if (_projects.TryGetValue(buildId, out var existingState))
        {
            if (ReferenceEquals(existingState, state))
            {
                return existingState;
            }

            throw new InvalidOperationException(
                $"A different project runtime state is already registered for BuildId '{buildId}'.");
        }

        _projects[buildId] = state;
        return state;
    }

    public ProjectRuntimeState? GetByBuildId(Guid buildId) => _projects.TryGetValue(buildId, out var state) ? state : null;

    // ConcurrentDictionary.Values returns a snapshot copy as of that moment, so the caller does not need to copy it again
    public ICollection<ProjectRuntimeState> GetAll() => _projects.Values;
}
