using System.Xml.Linq;
using RealtimeDebugger.Observation.Infrastructure;
using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Tests.Unit.Observation;

/// <summary>What the start of the debugger puts in `.rtd/`: the marker that turns on instrumentation, and the `.gitignore` that hides it. What the user has there stays as it is.</summary>
/// <remarks>That the instrumentation package accepts the content is tested where the package is (Integration, InstrumentationMarkerFormTests).</remarks>
public sealed class RtdDirectoryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rtd-directory-").FullName;

    private string Rtd => Path.Combine(_root, ".rtd");

    private string Marker => Path.Combine(Rtd, "instrument.props");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Prepare_ShouldCreateTheDirectory_WithTheGitIgnoreAndTheMarker()
    {
        var preparation = RtdDirectory.Prepare(Rtd);

        Assert.Equal(new RtdDirectoryPreparation(DirectoryCreated: true, WrittenMarkerPath: Marker), preparation);
        Assert.Equal(RtdGitIgnore.Content, File.ReadAllText(Path.Combine(Rtd, ".gitignore")));
        var values = XDocument.Load(Marker).Root!.Element("PropertyGroup")!.Elements().Select(value => (value.Name.LocalName, value.Value));
        Assert.Equal([("RtdbAuto", "true"), ("RtdbOnly", ""), ("RtdbExcept", "")], values);
    }

    [Fact]
    public void Prepare_ShouldNotTouchFilesThatExist()
    {
        Directory.CreateDirectory(Rtd);
        File.WriteAllText(Marker, "switched off by the user");
        File.WriteAllText(Path.Combine(Rtd, ".gitignore"), "session/");

        var preparation = RtdDirectory.Prepare(Rtd);

        Assert.Equal(new RtdDirectoryPreparation(DirectoryCreated: false, WrittenMarkerPath: null), preparation);
        Assert.Equal("switched off by the user", File.ReadAllText(Marker));
        Assert.Equal("session/", File.ReadAllText(Path.Combine(Rtd, ".gitignore")));
    }
}
