namespace RealtimeDebugger.Observation.Infrastructure;

/// <summary>The marker `.rtd/instrument.props`: while it is there with `RtdbAuto` true, the ordinary Debug builds below that folder are instrumented.</summary>
/// <remarks>
/// The reader is the instrumentation package (RealtimeDebugger.Instrumentation.decide.targets). It imports the file only when the whole of it is the three values and comments,
/// so <see cref="Content"/> stays within that form: no other elements, no attributes, and neither "greater than" signs nor double hyphens inside comments.
/// </remarks>
internal static class InstrumentationMarkerFile
{
    public const string FileName = "instrument.props";

    public const string Content = """
        <Project>
          <!-- Written once by RealtimeDebugger (rtd), and not changed by it afterwards. It is a setting of this working copy: keep it out of git.
               Builds use it only while it holds nothing but these three values and comments. -->
          <PropertyGroup>
            <!-- true: Debug builds of the projects that reference the package RealtimeDebugger.Instrumentation are instrumented.
                 To switch that off, write false here. (If you delete the file, rtd writes it again at its next start.) -->
            <RtdbAuto>true</RtdbAuto>
            <!-- Project names separated by semicolons. When not empty, only these are instrumented. A test project is instrumented only when it is listed here. -->
            <RtdbOnly></RtdbOnly>
            <!-- Project names separated by semicolons. These are not instrumented. -->
            <RtdbExcept></RtdbExcept>
          </PropertyGroup>
        </Project>

        """;

    /// <summary>Writes the marker into the `.rtd` directory if there is none. An existing one is the user's and is not touched.</summary>
    /// <returns>The path of the marker if it was written, and null if there was one.</returns>
    public static string? EnsureIn(string rtdDirectory)
    {
        var path = Path.Combine(rtdDirectory, FileName);
        if (File.Exists(path))
        {
            return null;
        }

        // CreateNew: another debugger may have written it (and the user edited it) in between
        using var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write));
        writer.Write(Content);
        return path;
    }
}
