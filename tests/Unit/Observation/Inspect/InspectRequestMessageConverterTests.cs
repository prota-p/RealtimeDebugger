using RealtimeDebugger.Observation.Application.Conversion;

namespace RealtimeDebugger.Tests.Unit.Observation.Inspect;

public sealed class InspectRequestMessageConverterTests
{
    private static readonly Guid BuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-000000000005");

    [Fact]
    public void Convert_ShouldMapRequestFields()
    {
        var message = InspectRequestMessageConverter.Convert(
            requestId: "req-30",
            buildId: BuildId,
            statementId: 7,
            expression: "orders[0].Customer",
            extent: null);

        Assert.Equal("req-30", message.RequestId);
        Assert.Equal(BuildId, message.BuildIdGuid);
        Assert.Equal(7, message.StatementId);
        Assert.Equal("orders[0].Customer", message.Expression);
    }
}
