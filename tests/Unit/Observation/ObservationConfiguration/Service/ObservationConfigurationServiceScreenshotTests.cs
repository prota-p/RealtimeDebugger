using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration.Service;

/// <summary>
/// Verifies what is specific to `Screenshot`. Unlike a row, **the debugger itself realizes it**, so
/// it uses the same path for the ledger, the Revision, the entrance and persistence, while nothing is sent to the debuggee and it does not appear in the Binding Report. The intent is outside the Observation Sets, one per project.
/// </summary>
/// <remarks>The capture worker side (<see cref="Screenshots.ScreenshotCaptureWorkerTests"/>) pins the judgment of whether to capture (Bound / Unbound / Invalid).</remarks>
public sealed class ObservationConfigurationServiceScreenshotTests
{
    private const int ProcessId = 1234;
    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;
    private static readonly Guid BuildId = Guid.NewGuid();

    [Fact]
    public async Task PutScreenshotAsync_ShouldStoreTheEntryOutsideTheSets_AndSendNothingToTheDebuggee()
    {
        var service = CreateService(out var registry, out var sentMessages);
        var reports = new List<ObservationConfigurationBindingReport>();
        service.BindingReported += reports.Add;

        var acceptance = await service.PutScreenshotAsync(
            WindowScreenshot(ProjectStableKey, "BlazorApp1", "msedge"),
            TestContext.Current.CancellationToken);

        Assert.True(acceptance.IsAccepted);
        var entry = Assert.Single(registry.Current.Accepted.Screenshots.Values);
        Assert.Equal(ProjectStableKey, entry.ProjectStableKey);
        Assert.Equal(ScreenshotTargetKind.Window, entry.Target);
        Assert.Equal("BlazorApp1", entry.Window!.TitleContains);
        Assert.Equal("msedge", entry.Window.ProcessName);
        Assert.True(registry.Current.Accepted.Sets[ObservationSet.DefaultId].IsPristine);

        // The debugger itself realizes it: there is no `Screenshot` message on the wire, and the kind does not appear in the Binding Report either
        Assert.DoesNotContain(sentMessages, message => message.GetType().Name.Contains("Screenshot", StringComparison.Ordinal));
        Assert.DoesNotContain(reports, report => report.ObservationConfigurationKind == ObservationConfigurationKind.Screenshot);
    }

    [Fact]
    public async Task PutScreenshotAsync_ShouldReplaceTheEntry_WhenTheProjectIsTheSame()
    {
        var service = CreateService(out var registry, out _);

        await service.PutScreenshotAsync(new ScreenshotEntry(ProjectStableKey, ScreenshotTargetKind.Process), TestContext.Current.CancellationToken);
        await service.PutScreenshotAsync(new ScreenshotEntry(ProjectStableKey, ScreenshotTargetKind.Desktop), TestContext.Current.CancellationToken);

        var entry = Assert.Single(registry.Current.Accepted.Screenshots.Values);
        Assert.Equal(ScreenshotTargetKind.Desktop, entry.Target);
    }

    [Fact]
    public async Task PutScreenshotAsync_ShouldAcceptEntriesOfTwoProjects_BecauseAConflictIsInvalidNotRejected()
    {
        // A conflict between the targets of 2 projects run by one run is handled by the capture worker's judgment (Invalid), not by input validation (recording.md「外部観測: Screenshot」).
        var service = CreateService(out var registry, out _);

        await service.PutScreenshotAsync(new ScreenshotEntry(ProjectStableKey, ScreenshotTargetKind.Process), TestContext.Current.CancellationToken);
        var acceptance = await service.PutScreenshotAsync(new ScreenshotEntry("apps/Other", ScreenshotTargetKind.Desktop), TestContext.Current.CancellationToken);

        Assert.True(acceptance.IsAccepted);
        Assert.Equal(2, registry.Current.Accepted.Screenshots.Count);
    }

    public static TheoryData<ScreenshotEntry> InvalidTargets => new()
    {
        // `window` without a selector / a selector on something other than `window` = what to capture cannot be read
        new ScreenshotEntry(ProjectStableKey, ScreenshotTargetKind.Window),
        new ScreenshotEntry(ProjectStableKey, ScreenshotTargetKind.Process, new WindowSelector("Terminal")),
        new ScreenshotEntry(ProjectStableKey, ScreenshotTargetKind.Desktop, new WindowSelector("Terminal")),
    };

    [Theory]
    [MemberData(nameof(InvalidTargets))]
    public async Task PutScreenshotAsync_ShouldReject_WhenTargetAndSelectorDisagree(ScreenshotEntry entry)
    {
        var service = CreateService(out var registry, out _);

        var acceptance = await service.PutScreenshotAsync(entry, TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        var error = Assert.Single(acceptance.ValidationErrors);
        Assert.Equal(ObservationConfigurationValidationErrorKind.InvalidScreenshotTarget, error.Kind);
        Assert.Equal($"screenshots['{ProjectStableKey}']", error.Location);
        Assert.Equal(0, registry.Current.Revision);
    }

    [Fact]
    public async Task PutScreenshotAsync_ShouldReject_WhenTheProjectStableKeyIsInvalid()
    {
        var service = CreateService(out var registry, out _);

        var acceptance = await service.PutScreenshotAsync(
            new ScreenshotEntry("/bad/key", ScreenshotTargetKind.Process),
            TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        Assert.Equal(ObservationConfigurationValidationErrorKind.InvalidProjectStableKey, Assert.Single(acceptance.ValidationErrors).Kind);
        Assert.Equal(0, registry.Current.Revision);
    }

    [Fact]
    public async Task RemoveScreenshotAsync_ShouldRemoveTheEntry()
    {
        var service = CreateService(out var registry, out _);
        await service.PutScreenshotAsync(new ScreenshotEntry(ProjectStableKey, ScreenshotTargetKind.Process), TestContext.Current.CancellationToken);

        var acceptance = await service.RemoveScreenshotAsync(ProjectStableKey, TestContext.Current.CancellationToken);

        Assert.True(acceptance.IsAccepted);
        Assert.Empty(registry.Current.Accepted.Screenshots);
    }

    [Fact]
    public async Task RemoveScreenshotAsync_ShouldReportEntryNotFound_WhenTheProjectHasNone()
    {
        var service = CreateService(out _, out _);

        var acceptance = await service.RemoveScreenshotAsync("apps/Missing", TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        var error = Assert.Single(acceptance.ValidationErrors);
        Assert.Equal(ObservationConfigurationValidationErrorKind.EntryNotFound, error.Kind);
        Assert.Equal("screenshots['apps/Missing']", error.Location);
    }

    /// <summary>A `Screenshot` is permanent: it stays even when the current set is switched or removed.</summary>
    [Fact]
    public async Task Screenshot_ShouldSurviveSwitchingAndRemovingTheCurrentSet()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry, out _);
        await service.PutScreenshotAsync(new ScreenshotEntry(ProjectStableKey, ScreenshotTargetKind.Process), ct);
        await service.PutSetAsync(Set("order-flow"), ct);

        await service.SetCurrentSetAsync("order-flow", ct);
        Assert.Single(registry.Current.Accepted.Screenshots);

        await service.RemoveSetAsync("order-flow", ct);
        Assert.Single(registry.Current.Accepted.Screenshots);
    }

    [Fact]
    public async Task ObservationConfigurationChanged_ShouldCarryTheScreenshotEntry()
    {
        // The capture worker learns the intent only from this event (the wiring is one line in the orchestrator).
        var service = CreateService(out _, out _);
        ObservationConfigurationSnapshot? seen = null;
        service.ObservationConfigurationChanged += snapshot => seen = snapshot;

        await service.PutScreenshotAsync(new ScreenshotEntry(ProjectStableKey, ScreenshotTargetKind.Desktop), TestContext.Current.CancellationToken);

        Assert.NotNull(seen);
        Assert.Equal(ScreenshotTargetKind.Desktop, Assert.Single(seen.Accepted.Screenshots.Values).Target);
    }

    private static ObservationConfigurationService CreateService(out ObservationConfigurationRegistry registry, out List<IProtocolMessage> sentMessages)
    {
        var repository = new ProcessRepository();
        new ObservedProcessBuilder()
            .WithProcessId(ProcessId)
            .WithProject(BuildId, statementCount: 10)
            .RegisterTo(repository);
        var messages = new List<IProtocolMessage>();
        sentMessages = messages;
        return ObservationServiceFactory.CreateObservationConfigurationService(repository, out registry, new CapturingObservationConfigurationMessageSender(messages));
    }
}
