using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Tests.Unit.Observation;

/// <summary>The state of the output destination: whether RtdRootPath is set resolves to the single "absolute path of .rtd/".</summary>
public sealed class RtdRootStateTests
{
    [Fact]
    public void Resolve_ShouldBeUnavailable_WhenObservationConfigurationRootPathIsNotSet()
    {
        var state = RtdRootState.Resolve(new DebuggerHostOptions { RtdRootPath = null });

        Assert.False(state.IsAvailable);
        Assert.Null(state.DirectoryPath);
        Assert.Same(RtdRootState.Unavailable, state);
    }

    [Fact]
    public void Resolve_ShouldPointToRtdDirectory_UnderTheFullPathOfTheRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "rtd-root-state-test");

        var state = RtdRootState.Resolve(new DebuggerHostOptions { RtdRootPath = root });

        Assert.True(state.IsAvailable);
        Assert.Equal(Path.Combine(Path.GetFullPath(root), ".rtd"), state.DirectoryPath);
    }
}
