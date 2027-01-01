using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Application.Inspect;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using ProtocolInspectResponseStatus = RealtimeDebugger.Protocol.Messages.InspectResponseStatus;
using PublicInspectResponseStatus = RealtimeDebugger.Observation.Public.Inspect.InspectResponseStatus;
using DomainVariableKind = RealtimeDebugger.Observation.Domain.Models.Trace.VariableKind;

namespace RealtimeDebugger.Tests.Unit.Observation.Inspect;

/// <summary>Unit tests of InspectRequestService: resolving what is named (run id + BuildId), correlation by request id, and the completion rules on disconnect.</summary>
public sealed class InspectRequestServiceTests
{
    private const int ProcessId = 1234;
    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;

    private static readonly Guid RunId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
    private static readonly Guid BuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-000000000006");

    [Fact]
    public async Task RequestInspectAsync_ShouldCompleteWithConvertedResponse_WhenResponseArrivesWithMatchingRequestId()
    {
        var service = CreateService(requestId: "req-1");

        var requestTask = service.RequestInspectAsync(
            RunId,
            BuildId,
            statementId: 3,
            expression: "p",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(requestTask.IsCompleted);

        var responseMessage = new InspectResponseMessage
        {
            RequestId = "req-1",
            BuildIdGuid = BuildId,
            StatementId = 3,
            Expression = "p",
            Status = ProtocolInspectResponseStatus.Success
        };
        responseMessage.Result = new VariableNode
        {
            Name = "p",
            TypeName = "Example.Person",
            Summary = "Person",
            Kind = VariableKind.Object,
            Children =
            {
                new VariableNode
                {
                    Name = "Age",
                    TypeName = "System.Int32",
                    Summary = "42",
                    Kind = VariableKind.Primitive
                }
            }
        };
        service.HandleResponse(responseMessage);

        var response = await requestTask;

        // The response returns what was named (run id + BuildId) and the name it is called by (ProjectStableKey).
        Assert.Equal("req-1", response.RequestId);
        Assert.Equal(RunId, response.RunId);
        Assert.Equal((BuildId, ProjectStableKey), (response.BuildId, response.ProjectStableKey));
        Assert.Equal(3, response.StatementId);
        Assert.Equal("p", response.Expression);
        Assert.Equal(PublicInspectResponseStatus.Success, response.Status);
        Assert.Equal(string.Empty, response.ErrorSummary);
        Assert.NotNull(response.Result);
        Assert.Equal("p", response.Result.Name);
        var child = Assert.Single(response.Result.Children);
        Assert.Equal("Age", child.Name);
        Assert.Equal("System.Int32", child.TypeName);
        Assert.Equal("42", child.Summary);
        Assert.Equal(DomainVariableKind.Primitive, child.Kind);
    }

    [Fact]
    public async Task RequestInspectAsync_ShouldSendTheNamedBuildId_OnTheWire()
    {
        InspectRequestMessage? sent = null;
        var service = CreateService(
            requestId: "req-wire",
            sender: ObservationServiceFactory.CreateInspectSender((_, message, _) =>
            {
                sent = (InspectRequestMessage)message;
                return Task.FromResult(true);
            }));

        var requestTask = service.RequestInspectAsync(RunId, BuildId, statementId: 3, expression: "p", cancellationToken: TestContext.Current.CancellationToken);
        service.HandleResponse(new InspectResponseMessage { RequestId = "req-wire", Status = ProtocolInspectResponseStatus.Success });
        await requestTask;

        // The wire also names the project by the identity of Execution Facts (BuildId).
        Assert.NotNull(sent);
        Assert.Equal(BuildId, sent.BuildIdGuid);
        Assert.Equal(3, sent.StatementId);
    }

    [Fact]
    public async Task RequestInspectAsync_ShouldSurfaceNonSuccessStatusAndErrorSummary()
    {
        var service = CreateService(requestId: "req-unsupported");

        var requestTask = service.RequestInspectAsync(
            RunId,
            BuildId,
            statementId: 3,
            expression: "unknown",
            cancellationToken: TestContext.Current.CancellationToken);

        service.HandleResponse(new InspectResponseMessage
        {
            RequestId = "req-unsupported",
            BuildIdGuid = BuildId,
            StatementId = 3,
            Expression = "unknown",
            Status = ProtocolInspectResponseStatus.Success,
            CompilationResult = new RealtimeDebugger.Protocol.Messages.TraceValueExpressionCompilationResult
            {
                StatementId = 12,
                Expression = "missing",
                Status = RealtimeDebugger.Protocol.Messages.TraceValueExpressionCompilationStatus.UnknownVariable,
                ErrorSummary = "unknown variable"
            },
            ErrorSummary = "Statement 3 does not declare variable 'unknown'."
        });

        var response = await requestTask;

        Assert.Equal(PublicInspectResponseStatus.Success, response.Status);
        Assert.Equal(
            RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationStatus.UnknownVariable,
            response.CompilationResult?.Status);
        Assert.Contains("unknown", response.ErrorSummary);
        Assert.Null(response.Result);
    }

    [Fact]
    public void HandleResponse_ShouldIgnoreUnknownRequestId()
    {
        var service = CreateService(requestId: "req-never-sent");

        // A response without a pending request does not correlate and is silently discarded.
        service.HandleResponse(new InspectResponseMessage
        {
            RequestId = "unknown",
            Status = ProtocolInspectResponseStatus.Success
        });
    }

    [Fact]
    public async Task RequestInspectAsync_ShouldAbandonPendingRequest_WhenCancelled()
    {
        var service = CreateService(requestId: "req-cancelled");
        using var cts = new CancellationTokenSource();

        var requestTask = service.RequestInspectAsync(
            RunId,
            BuildId,
            statementId: 3,
            expression: "p",
            cancellationToken: cts.Token);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => requestTask);

        // A late response that arrives after the cancel is ignored, because the pending request has already been removed.
        service.HandleResponse(new InspectResponseMessage
        {
            RequestId = "req-cancelled",
            Status = ProtocolInspectResponseStatus.Success
        });
    }

    [Fact]
    public async Task AbandonPendingRequestsForProcess_ShouldCompletePendingRequest_WithDisconnected()
    {
        var service = CreateService(requestId: "req-abandoned");

        var requestTask = service.RequestInspectAsync(
            RunId,
            BuildId,
            statementId: 3,
            expression: "p",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(requestTask.IsCompleted);

        service.AbandonPendingRequestsForRun(RunId);

        // A disconnect before the response is returned as a status, not an exception (HTTP / UI use the same classification). The run existed, so it does not say "no such run". What was named is copied as is.
        var response = await requestTask;
        Assert.Equal(PublicInspectResponseStatus.Disconnected, response.Status);
        Assert.Equal(RunId, response.RunId);
        Assert.Equal(BuildId, response.BuildId);
        Assert.Equal(3, response.StatementId);
        Assert.Equal("p", response.Expression);
        Assert.Equal(string.Empty, response.ErrorSummary);
        Assert.Null(response.Result);
    }

    [Fact]
    public async Task AbandonPendingRequestsForProcess_ShouldIgnoreLateResponse_AfterAbandonment()
    {
        var service = CreateService(requestId: "req-abandoned-then-late");

        var requestTask = service.RequestInspectAsync(
            RunId,
            BuildId,
            statementId: 3,
            expression: "p",
            cancellationToken: TestContext.Current.CancellationToken);

        service.AbandonPendingRequestsForRun(RunId);
        Assert.Equal(PublicInspectResponseStatus.Disconnected, (await requestTask).Status);

        // A late response that arrives after the abandonment is ignored, because the pending request has already been removed (it does not complete twice).
        service.HandleResponse(new InspectResponseMessage
        {
            RequestId = "req-abandoned-then-late",
            Status = ProtocolInspectResponseStatus.Success
        });
    }

    [Fact]
    public async Task AbandonPendingRequestsForProcess_ShouldNotAffectRequestsForOtherProcesses()
    {
        var otherRunId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
        var service = CreateService(requestId: "req-other-process", additionalRun: (ProcessId + 1, otherRunId));

        var requestTask = service.RequestInspectAsync(
            otherRunId,
            BuildId,
            statementId: 3,
            expression: "p",
            cancellationToken: TestContext.Current.CancellationToken);

        service.AbandonPendingRequestsForRun(RunId);
        Assert.False(requestTask.IsCompleted);

        service.HandleResponse(new InspectResponseMessage
        {
            RequestId = "req-other-process",
            BuildIdGuid = BuildId,
            StatementId = 3,
            Expression = "p",
            Status = ProtocolInspectResponseStatus.Success
        });
        var response = await requestTask;
        Assert.Equal(PublicInspectResponseStatus.Success, response.Status);
        Assert.Equal(otherRunId, response.RunId);
    }

    [Fact]
    public async Task RequestInspectAsync_ShouldReturnDisconnected_WhenPeerSessionIsAbsent()
    {
        var service = CreateService(
            requestId: "req-peer-gone",
            sender: ObservationServiceFactory.CreateInspectSender(static (_, _, _) => Task.FromResult(false)));

        // When the peer is absent (it disconnected after the resolve), do not wait for a response that will not come; return immediately as disconnected.
        var response = await service.RequestInspectAsync(
            RunId,
            BuildId,
            statementId: 3,
            expression: "p",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(PublicInspectResponseStatus.Disconnected, response.Status);

        // A late response that arrives after the fail-fast is ignored, because the pending request has already been removed.
        service.HandleResponse(new InspectResponseMessage
        {
            RequestId = "req-peer-gone",
            Status = ProtocolInspectResponseStatus.Success
        });
    }

    [Fact]
    public async Task RequestInspectAsync_ShouldReturnRunNotFound_WhenRunIsNotRegistered()
    {
        var sent = false;
        var service = CreateService(
            requestId: "req-no-run",
            sender: ObservationServiceFactory.CreateInspectSender((_, _, _) => { sent = true; return Task.FromResult(true); }));

        var response = await service.RequestInspectAsync(
            Guid.NewGuid(),
            BuildId,
            statementId: 3,
            expression: "p",
            cancellationToken: TestContext.Current.CancellationToken);

        // Never send to a run that is not registered (including one that has ended).
        Assert.Equal(PublicInspectResponseStatus.RunNotFound, response.Status);
        Assert.Equal(string.Empty, response.RequestId);
        Assert.False(sent);
    }

    [Fact]
    public async Task RequestInspectAsync_ShouldReturnProjectNotFound_WhenTheBuildIsNotInTheRun()
    {
        var service = CreateService(requestId: "req-no-project");
        var otherBuildId = Guid.NewGuid();

        var unknown = await service.RequestInspectAsync(RunId, otherBuildId, statementId: 3, expression: "p", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(PublicInspectResponseStatus.ProjectNotFound, unknown.Status);
        Assert.Equal((otherBuildId, null), (unknown.BuildId, unknown.ProjectStableKey));
    }

    private static InspectRequestService CreateService(
        string requestId,
        (int ProcessId, Guid RunId)? additionalRun = null,
        RealtimeDebugger.Observation.Application.Inspect.IInspectMessageSender? sender = null)
    {
        var repository = new ProcessRepository();
        new ObservedProcessBuilder()
            .WithProcessId(ProcessId)
            .WithRunId(RunId)
            .WithProject(BuildId, statementCount: 8)
            .RegisterTo(repository);

        if (additionalRun is { } other)
        {
            new ObservedProcessBuilder()
                .WithProcessId(other.ProcessId)
                .WithRunId(other.RunId)
                .WithProcessName("OtherTestProcess")
                // Runs the same build in another process too (facts of the same BuildId are different facts if the run differs).
                .WithProject(BuildId, statementCount: 8)
                .RegisterTo(repository);
        }

        return ObservationServiceFactory.CreateInspectRequestService(repository, () => requestId, sender);
    }
}
