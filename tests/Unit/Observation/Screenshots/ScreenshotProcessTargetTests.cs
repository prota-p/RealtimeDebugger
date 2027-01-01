using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using static RealtimeDebugger.Tests.Unit.Observation.Screenshots.ScreenshotCaptureWorkerHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Screenshots;

/// <summary>
/// A `process` target chooses a window only by a process id the debugger confirmed for the connection of the run.
/// The id a run declares may be false, or an id of another machine, and would choose the window of an unrelated application of this PC.
/// </summary>
[Trait("Threat", "screenshot-target")]
public sealed class ScreenshotProcessTargetTests : IDisposable
{
    private readonly ScreenshotCaptureWorkerHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    /// <summary>A run that declares a process id that was not confirmed is not captured: no capture is opened for the declared id, and the intent says Invalid.</summary>
    [Fact]
    public void ProcessTarget_ShouldBeInvalid_AndOpenNoCapture_WhenTheDeclaredProcessIsNotConfirmed()
    {
        var worker = _harness.CreateWorker(ScreenshotTestData.ProcessIntent());
        RegisterUnconfirmedRun();
        worker.RunOnce();

        Assert.Equal(ScreenshotCoverageState.Invalid, _harness.CoverageOf(worker).State);
        Assert.Equal(0, _harness.Capturer.OpenCount);
        Assert.DoesNotContain(_harness.ReadLines(), IsFrame);
    }

    /// <summary>The same run is captured once it reconnects on a connection that confirms it, and stops when it reconnects on one that does not.</summary>
    [Fact]
    public void ProcessTarget_ShouldFollowTheConfirmation_WhenTheRunReconnects()
    {
        var worker = _harness.CreateWorker(ScreenshotTestData.ProcessIntent());
        var process = RegisterUnconfirmedRun();
        worker.RunOnce();

        _harness.Processes.Rebind(process, Guid.NewGuid(), confirmedProcessId: ProcessId);
        worker.RunOnce();
        Assert.Equal(ScreenshotCoverageState.Capturing, _harness.CoverageOf(worker).State);
        Assert.Equal(1, _harness.Capturer.OpenCount);

        _harness.Processes.Rebind(process, Guid.NewGuid(), confirmedProcessId: null);
        worker.RunOnce();
        Assert.Equal(ScreenshotCoverageState.Invalid, _harness.CoverageOf(worker).State);
        Assert.True(_harness.Capturer.Capture(ProcessId).Disposed);
    }

    /// <summary>The preview of a candidate gets the same judgment: a process id is previewed only when it is confirmed for a connected run. Other kinds of target are not chosen by a declared id.</summary>
    [Fact]
    public void Preview_ShouldBeAllowed_OnlyForAConfirmedProcessOfAConnectedRun()
    {
        ObservedProcess[] connected =
        [
            new ObservedProcessBuilder().WithProcessId(100).Build(),
            new ObservedProcessBuilder().WithProcessId(200).WithUnconfirmedProcess().Build(),
        ];

        Assert.True(ScreenshotCapturePlan.IsCapturable(ScreenshotTarget.Process(100), connected));
        Assert.False(ScreenshotCapturePlan.IsCapturable(ScreenshotTarget.Process(200), connected));
        Assert.False(ScreenshotCapturePlan.IsCapturable(ScreenshotTarget.Process(300), connected));
        Assert.False(ScreenshotCapturePlan.IsCapturable(ScreenshotTarget.Process(100), []));
        Assert.True(ScreenshotCapturePlan.IsCapturable(ScreenshotTarget.Desktop, []));
    }

    private ObservedProcess RegisterUnconfirmedRun()
        => new ObservedProcessBuilder()
            .WithProcessId(ProcessId)
            .WithUnconfirmedProcess()
            .WithRunId(_harness.RunId)
            .WithProject(Guid.NewGuid(), statementCount: 1)
            .RegisterTo(_harness.Processes);
}
