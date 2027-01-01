using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Infrastructure.Screenshots;

namespace RealtimeDebugger.Tests.Unit.Observation.Screenshots;

/// <summary>Reading images. The images of a Recording are something people hand over and their size is not trusted, so an image over the limit is not read and is `TooLarge`, distinct from `Missing`. IO uses real files.</summary>
public sealed class FileScreenshotStoreTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-screenshot-store-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    [Trait("Threat", "recording-paths")]
    public void ReadImage_ShouldReturnTooLarge_WhenImageIsLargerThanLimit()
    {
        var path = Path.Combine(_root, "tick-00000001.jpg");
        using (var stream = File.Create(path))
        {
            // The contents are not read, so only the length is extended (no time is spent on writing).
            stream.SetLength(IScreenshotStore.MaxImageBytes + 1);
        }

        // An image that is too large is not read, but is distinguished from "missing" ("unreadable").
        var image = new FileScreenshotStore().ReadImage(path);
        Assert.Equal(ReadStatus.TooLarge, image.Status);
    }

    /// <summary>Positive control: reads up to exactly the limit.</summary>
    [Fact]
    public void ReadImage_ShouldReturnBytes_WhenImageIsAtLimit()
    {
        var path = Path.Combine(_root, "tick-00000001.jpg");
        using (var stream = File.Create(path))
        {
            stream.SetLength(IScreenshotStore.MaxImageBytes);
        }

        var image = new FileScreenshotStore().ReadImage(path);

        Assert.True(image.TryGetValue(out var bytes));
        Assert.Equal(IScreenshotStore.MaxImageBytes, bytes.Length);
    }

    [Fact]
    public void ReadImage_ShouldReturnMissing_WhenImageIsMissing()
    {
        var image = new FileScreenshotStore().ReadImage(Path.Combine(_root, "missing.jpg"));

        Assert.Equal(ReadStatus.Missing, image.Status);
    }
}
