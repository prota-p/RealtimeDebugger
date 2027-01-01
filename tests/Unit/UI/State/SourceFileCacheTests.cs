using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>The remembering rules of the source line cache. Makes by hand the "cannot be read just once" state, which is hard to produce on purpose by running.</summary>
public sealed class SourceFileCacheTests
{
    /// <summary>
    /// Failing to read once happens, because of a lock right after a build or an unresolved root path. If that were remembered,
    /// the cache has no entry point for invalidation, so that file of that build would stay unreadable until the debugger is restarted.
    /// The reason it could not be read is returned as is (so that the display can tell it apart from "not selected").
    /// </summary>
    [Fact]
    public void Read_ShouldRetry_AfterTransientFailure()
    {
        var reader = new StubSourceFileReader { Result = SourceFileRead.Unreadable };
        var cache = new SourceFileCache(reader);

        Assert.Equal(SourceFileReadStatus.Unreadable, cache.Read(@"C:\repo\src\App\A.cs").Status);

        reader.Result = SourceFileRead.Of(["line 1", "line 2"]);

        Assert.Equal(["line 1", "line 2"], cache.Read(@"C:\repo\src\App\A.cs").Lines);
    }

    /// <summary>Lines that could be read are remembered (keeps it a cache that avoids rereading on every tick).</summary>
    [Fact]
    public void Read_ShouldNotReadAgain_AfterSuccess()
    {
        var reader = new StubSourceFileReader { Result = SourceFileRead.Of(["line 1"]) };
        var cache = new SourceFileCache(reader);

        cache.Read(@"C:\repo\src\App\A.cs");
        cache.Read(@"C:\repo\src\App\A.cs");

        Assert.Equal(1, reader.ReadCount);
    }

    private sealed class StubSourceFileReader : ISourceFileReader
    {
        public SourceFileRead Result { get; set; } = SourceFileRead.NotFound;

        public int ReadCount { get; private set; }

        public SourceFileRead Read(string absolutePath)
        {
            ReadCount++;
            return Result;
        }
    }
}
