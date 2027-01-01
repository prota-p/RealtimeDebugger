using RealtimeDebugger.UI.Public;

namespace RealtimeDebugger.Tests.Integration.Support;

/// <summary>Plays the host in UI tests. The RCL does not know the file system, so the test side provides the implementation.</summary>
internal sealed class TestSourceFileReader : ISourceFileReader
{
    public SourceFileRead Read(string absolutePath) =>
        File.Exists(absolutePath) ? SourceFileRead.Of(File.ReadAllLines(absolutePath)) : SourceFileRead.NotFound;
}
