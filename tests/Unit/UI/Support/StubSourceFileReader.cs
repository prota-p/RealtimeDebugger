using RealtimeDebugger.UI.Public;

namespace RealtimeDebugger.Tests.Unit.UI.Support;

/// <summary>A stub for reading source files. Returns the same result for every path (so that tests that draw panes through DI need no real files).</summary>
internal sealed class StubSourceFileReader(SourceFileRead read) : ISourceFileReader
{
    public StubSourceFileReader(IReadOnlyList<string> lines)
        : this(SourceFileRead.Of(lines))
    {
    }

    public SourceFileRead Read(string absolutePath) => read;
}
