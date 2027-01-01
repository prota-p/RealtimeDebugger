using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Tests.Unit.Protocol;

/// <summary>
/// Fits one registration message in the limit of the receiving side: if it fits, it stays as is; if it exceeds, the source is removed and it states TOO_LARGE; if it still exceeds, the Map is removed too.
/// The limit is made small with an argument (no large arrays are allocated).
/// </summary>
public sealed class ProjectRegistrationSizeLimiterTests
{
    [Fact]
    public void Fit_ShouldKeepEverything_WhenTheRegistrationFits()
    {
        var message = Registration(mapBytes: 100, snapshotBytes: 100);

        Assert.Equal(ProjectRegistrationFit.Fits, ProjectRegistrationSizeLimiter.Fit(message, maxBytes: 1_000));

        Assert.Equal((100, 100, SourceSnapshotStatus.Included), Shape(message));
    }

    [Fact]
    public void Fit_ShouldDropTheSourceSnapshot_AndSayTooLarge_WhenOnlyTheMapFits()
    {
        var message = Registration(mapBytes: 100, snapshotBytes: 2_000);

        Assert.Equal(ProjectRegistrationFit.SourceSnapshotDropped, ProjectRegistrationSizeLimiter.Fit(message, maxBytes: 1_000));

        Assert.Equal((100, 0, SourceSnapshotStatus.TooLarge), Shape(message));
    }

    [Fact]
    public void Fit_ShouldDropTheMapToo_WhenTheMapAloneDoesNotFit()
    {
        var message = Registration(mapBytes: 2_000, snapshotBytes: 100);

        Assert.Equal(ProjectRegistrationFit.MapDropped, ProjectRegistrationSizeLimiter.Fit(message, maxBytes: 1_000));

        Assert.Equal((0, 0, SourceSnapshotStatus.TooLarge), Shape(message));
    }

    [Fact]
    public void MaxRegistrationBytes_ShouldLeaveRoomUnderTheReceiveLimit()
        => Assert.True(ProjectRegistrationSizeLimiter.MaxRegistrationBytes < RealtimeDebugger.Protocol.Transport.WebSocketMessageBroker.MaxMessageBytes);

    private static ProjectRegistrationMessage Registration(int mapBytes, int snapshotBytes) => new()
    {
        BuildIdGuid = Guid.NewGuid(),
        ProjectName = "App",
        InstrumentationMapBytes = new byte[mapBytes],
        SourceSnapshotBytes = new byte[snapshotBytes],
        SourceSnapshotStatus = SourceSnapshotStatus.Included,
    };

    private static (int MapBytes, int SnapshotBytes, SourceSnapshotStatus Status) Shape(ProjectRegistrationMessage message)
        => (message.InstrumentationMapBytes.Length, message.SourceSnapshotBytes?.Length ?? 0, message.SourceSnapshotStatus);
}
