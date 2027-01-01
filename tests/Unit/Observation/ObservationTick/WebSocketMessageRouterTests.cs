using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationTick;

public sealed class WebSocketMessageRouterTests
{
    [Fact]
    public async Task SendToAsync_ShouldReturnFalse_ForUnknownSession()
    {
        var router = ObservationServiceFactory.CreateSessionlessRouter();

        var accepted = await router.SendToAsync(
            Guid.NewGuid(),
            new ObservationTickMessage { TickSeq = 1 },
            TestContext.Current.CancellationToken);

        Assert.False(accepted);
    }
}
