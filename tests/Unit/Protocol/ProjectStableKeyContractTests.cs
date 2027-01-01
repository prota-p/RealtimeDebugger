using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Tests.Unit.Protocol;

public sealed class ProjectStableKeyContractTests
{
    [Theory]
    [InlineData(".")]
    [InlineData("src/App")]
    [InlineData("src/My App")]
    public void IsValidObservationConfigurationValue_ShouldAcceptAddressableKeys(string value)
    {
        Assert.True(ProjectStableKeyContract.IsValidObservationConfigurationValue(value));
        Assert.True(ProjectStableKeyContract.IsValidMapValue(value));
    }

    [Fact]
    public void IsValidMapValue_ShouldAcceptEmpty_AsMarkerAbsent()
    {
        Assert.True(ProjectStableKeyContract.IsValidMapValue(string.Empty));
        Assert.False(ProjectStableKeyContract.IsValidObservationConfigurationValue(string.Empty));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("/src/App")]
    [InlineData("src\\App")]
    [InlineData("src//App")]
    [InlineData("src/App/")]
    [InlineData("src/./App")]
    [InlineData("src/../App")]
    [InlineData("..")]
    public void Values_ShouldRejectInvalidLexicalForms(string? value)
    {
        Assert.False(ProjectStableKeyContract.IsValidObservationConfigurationValue(value));
        Assert.False(ProjectStableKeyContract.IsValidMapValue(value));
    }

    /// <summary>
    /// The key becomes the destination of the records (`.rtd/session/runs/&lt;run&gt;/&lt;key&gt;/`). If a form with a drive, UNC, an alternate data stream, or
    /// a form Windows reads as another name were accepted, the destination would be outside `.rtd` (the inputs of L-17).
    /// </summary>
    [Theory]
    [Trait("Threat", "session-write-path")]
    [InlineData("C:/x")]
    [InlineData("C:/Users/someone/target")]
    [InlineData("C:foo")]
    [InlineData("src/a:stream")]
    [InlineData("src/a::$DATA")]
    [InlineData("//host/share/x")]
    [InlineData("\\\\host\\share\\x")]
    [InlineData("//?/C:/x")]
    [InlineData("src/App.")]
    [InlineData("src/App ")]
    [InlineData("src/App./x")]
    [InlineData("CON")]
    [InlineData("src/NUL.txt")]
    [InlineData("src/com1")]
    [InlineData("src/a\u0001b")]
    [InlineData("./src")]
    public void Values_ShouldReject_WhenKeyCanLeaveTheSessionDirectory(string value)
    {
        Assert.False(ProjectStableKeyContract.IsValidObservationConfigurationValue(value));
        Assert.False(ProjectStableKeyContract.IsValidMapValue(value));
    }

    [Fact]
    public void Values_ShouldNotNormalizeCase()
    {
        Assert.True(ProjectStableKeyContract.IsValidObservationConfigurationValue("src/MyApp"));
        Assert.True(ProjectStableKeyContract.IsValidObservationConfigurationValue("SRC/MYAPP"));
        Assert.NotEqual("src/MyApp", "SRC/MYAPP", StringComparer.Ordinal);
    }
}
