using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Tests.Unit.Observation.Messaging;

/// <summary>Matching of the Access Token: allowed only when all the characters match (a prefix match, a different length, empty, and null are not allowed).</summary>
public sealed class AccessTokenTests
{
    // A value made for the tests (not the value of a real launch).
    private const string Expected = "unit-test-access-token";

    [Fact]
    public void Matches_ShouldAccept_WhenValueIsEqual()
    {
        Assert.True(AccessToken.Matches(Expected, Expected));
    }

    [Theory]
    [Trait("Threat", "port-token")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unit-test-access-toke")]
    [InlineData("unit-test-access-tokenx")]
    [InlineData("UNIT-TEST-ACCESS-TOKEN")]
    [InlineData("unit-test-access-tokeN")]
    public void Matches_ShouldReject_WhenValueDiffers(string? presented)
    {
        Assert.False(AccessToken.Matches(Expected, presented));
    }

    [Fact]
    public void FilePath_ShouldBeNamedByControlApiPort()
    {
        Assert.Equal("debugger-5000.json", AccessToken.FileName(5000));
        Assert.Equal(Path.Combine(AccessToken.Directory(), "debugger-5310.json"), AccessToken.FilePath(5310));
    }
}
