using RealtimeDebugger.Observation.Application.ObservationConfiguration;

namespace RealtimeDebugger.Observation.Public;

/// <summary>Whether the output location (the `.rtd/` directory) exists. One state that enables / disables configuration persistence, session output, Freeze and the Recording list together.</summary>
/// <remarks>
/// When <see cref="DebuggerHostOptions.RtdRootPath"/> is absent, "cannot persist", "cannot Freeze" and "Recordings do not appear in the list" are not separate problems but aspects of this one state.
/// It is decided at startup and does not change afterwards, so it has no event.
/// </remarks>
public sealed record RtdRootState(string? DirectoryPath)
{
    public static readonly RtdRootState Unavailable = new((string?)null);

    /// <summary>The output location exists (it has the absolute path of `.rtd/`).</summary>
    public bool IsAvailable => DirectoryPath != null;

    /// <summary>Resolves from options. If `RtdRootPath` is null, there is no output location.</summary>
    public static RtdRootState Resolve(DebuggerHostOptions options)
        => options.RtdRootPath == null
            ? Unavailable
            : new RtdRootState(Path.Combine(Path.GetFullPath(options.RtdRootPath), ObservationConfigurationFileLayout.RtdDirectoryName));
}
