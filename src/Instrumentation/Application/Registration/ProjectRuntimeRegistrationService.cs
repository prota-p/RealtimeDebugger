using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.Messages;
using System;

namespace RealtimeDebugger.Instrumentation.Application.Registration;

/// <summary>Assembles process / project registration messages and puts them in the send queue.</summary>
/// <remarks>
/// Registration is a contract to "announce again every time a connection is established" (the run id is the same value, assigned at startup). Announcing everything when a connection is established is done by
/// <see cref="AnnounceRegistrations"/>, and announcing projects added during a connection is done by <see cref="EnqueueProjectRegistration"/>.
/// </remarks>
internal sealed class ProjectRuntimeRegistrationService(
    OutboundMessageQueue messageQueue,
    ProjectRuntimeRepository projectRuntimeRepository,
    RunIdentityProvider runIdentityProvider,
    InstrumentationLog logger)
{
    private readonly OutboundMessageQueue _messageQueue = messageQueue;
    private readonly ProjectRuntimeRepository _projectRuntimeRepository = projectRuntimeRepository;
    private readonly RunIdentityProvider _runIdentityProvider = runIdentityProvider;
    private readonly InstrumentationLog _log = logger;

    /// <summary>Announces the registrations of the process + all projects again when a connection is established. Called from the dispatch loop (single-writer).</summary>
    /// <remarks>
    /// The debugger discards observation messages that arrive before registration, so the queue is reordered so that the registrations go out
    /// before messages already waiting in the queue (such as those requeued on disconnect).
    /// </remarks>
    public void AnnounceRegistrations()
    {
        var pendingMessages = _messageQueue.DequeueAll();
        try
        {
            var runIdentity = _runIdentityProvider.Current;
            var processMessage = ProcessRegistrationMessageConverter.Convert(
                runIdentity, Environment.CommandLine, Environment.MachineName);

            _messageQueue.Enqueue(processMessage);
            _log.Information($"Enqueued ProcessRegistration: PID={processMessage.ProcessId}, Name={processMessage.ProcessName}, RunId={runIdentity.RunId}");

            foreach (var projectState in _projectRuntimeRepository.GetAll())
            {
                EnqueueProjectRegistration(projectState);
            }
        }
#pragma warning disable RTD1801 // The debugger marks the run for observations of a project that could not be announced, as an unregistered BuildId
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            // The debugger reports what could not be announced as "observations from a connection whose run is unknown". The messages waiting to be sent are not discarded.
            _log.Error(ex, "Failed to announce registrations");
        }
        finally
        {
            foreach (var pendingMessage in pendingMessages)
            {
                _messageQueue.Enqueue(pendingMessage);
            }
        }
    }

    public void EnqueueProjectRegistration(ProjectRuntimeState projectState)
    {
        try
        {
            var message = ProjectRegistrationMessageConverter.Convert(projectState);
            switch (ProjectRegistrationSizeLimiter.Fit(message, ProjectRegistrationSizeLimiter.MaxRegistrationBytes))
            {
                case ProjectRegistrationFit.SourceSnapshotDropped:
                    _log.Warning($"The build snapshot of project {projectState.ProjectName} does not fit in one registration message ({ProjectRegistrationSizeLimiter.MaxRegistrationBytes} bytes); it is sent without the source.");
                    break;
                case ProjectRegistrationFit.MapDropped:
                    _log.Error($"The Instrumentation Map of project {projectState.ProjectName} does not fit in one registration message ({ProjectRegistrationSizeLimiter.MaxRegistrationBytes} bytes); the debugger will reject the project.");
                    break;
            }

            _messageQueue.Enqueue(message);
            _log.Information($"Enqueued ProjectRegistration: BuildId={message.BuildIdGuid}, ProjectName={message.ProjectName}");
        }
#pragma warning disable RTD1801 // The debugger marks the run for observations of a project that could not be announced, as an unregistered BuildId
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            // A null name is rejected at the entry point that reads the Map, so only a conversion bug gets here. The debugger marks the run for ticks of an unregistered project.
            _log.Error(ex, $"Failed to enqueue ProjectRegistration for project {projectState.ProjectName}");
        }
    }
}
