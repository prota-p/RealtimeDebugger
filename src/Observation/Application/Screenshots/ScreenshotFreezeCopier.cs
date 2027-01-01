using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Observation.Application.Screenshots;

/// <summary>At Freeze, copies the `Screenshot`s of a run to the Recording, only for the range cut out.</summary>
/// <remarks>
/// Layers 1 / 2 serialize the captured history, but `Screenshot`s are already files, so this is a copy
/// (the means differ, but it fits the general form "cut out the same tick range from each history source that rolls by the tick key, and bundle them").
/// The worker keeps writing to the same folder, so **it is tolerated that the image a row points to no longer exists** (eviction is from the oldest, so
/// a row without one is dropped as before the window). Never creates a rendezvous. Rows of images that exist but are unreadable are kept (the reader of the Recording says "unreadable"), and
/// the capture intervals (coverage rows) are copied even with 0 images (so that it is not read as "was not captured").
/// </remarks>
internal sealed class ScreenshotFreezeCopier(IScreenshotStore store)
{
    /// <summary>Copies [Begin, End] of the run. null if there is no row to copy at all (the whole field of `recording-info.json` is omitted).</summary>
    public RecordingJsonlFormatter.RecordingInfoScreenshots? Copy(
        RunScreenshotIndex? source,
        string recordingDirectory,
        string runDirectoryName,
        ulong beginTickSeq,
        ulong endTickSeq)
    {
        if (source == null)
        {
            return null;
        }

        var destination = Path.Combine(recordingDirectory, SessionFileLayout.BuildRunScreenshotsRelativePath(runDirectoryName));
        var rows = SelectRows(source.Index, beginTickSeq, endTickSeq);

        var copiedLines = new List<string> { source.Index.MetaLine };
        var frames = 0;
        var bytes = 0L;
        var notCopied = 0;

        foreach (var row in rows)
        {
            if (row is not ScreenshotFrameRow frame)
            {
                copiedLines.Add(ScreenshotIndexFormatter.FormatRow(row));
                continue;
            }

            // The image names are values of the row. Both the reading and writing sides assemble the path only when it stays under the folder (rows that do not are not copied).
            if (!ContainedPath.TryCombine(source.ScreenshotsDirectory, frame.FileName, out var imagePath)
                || !ContainedPath.TryCombine(source.ScreenshotsDirectory, frame.ThumbnailFileName, out var thumbnailPath)
                || !ContainedPath.TryCombine(destination, frame.FileName, out var imageDestination)
                || !ContainedPath.TryCombine(destination, frame.ThumbnailFileName, out var thumbnailDestination))
            {
                continue;
            }

            var image = store.ReadImage(imagePath);
            var thumbnail = store.ReadImage(thumbnailPath);
            if (image.Status == ReadStatus.Missing || thumbnail.Status == ReadStatus.Missing)
            {
                // A row that raced with eviction (eviction is from the oldest = before the window). Never leave "a row that points to nothing" in the Recording
                continue;
            }

            if (image.TryGetValue(out var imageBytes) && thumbnail.TryGetValue(out var thumbnailBytes))
            {
                store.WriteImage(imageDestination, imageBytes);
                store.WriteImage(thumbnailDestination, thumbnailBytes);
                frames++;
                bytes += frame.Bytes;
            }
            else
            {
                // An image that exists but is unreadable. Keep the row, and the reader of the Recording says "unreadable" (so that the previous screen is not returned as as-of)
                notCopied++;
            }

            copiedLines.Add(ScreenshotIndexFormatter.FormatRow(frame));
        }

        if (copiedLines.Count == 1)
        {
            return null;
        }

        store.ReplaceIndexAtomic(Path.Combine(destination, SessionFileLayout.ScreenshotIndexFileName), copiedLines);
        return new RecordingJsonlFormatter.RecordingInfoScreenshots(frames, bytes, notCopied);
    }

    /// <summary>
    /// In addition to the rows in the range, includes "the last frame row before Begin" and "the last coverage row before Begin",
    /// so that as-of and the interval judgment hold at the start of the range too. Without them, opening the Recording and seeking to around Begin
    /// would look like "nothing has been captured yet".
    /// </summary>
    private static IReadOnlyList<ScreenshotRow> SelectRows(ScreenshotIndex index, ulong beginTickSeq, ulong endTickSeq)
    {
        var selected = new List<ScreenshotRow>();

        if (index.Rows.OfType<ScreenshotCoverageRow>().LastOrDefault(row => row.TickSeq < beginTickSeq) is { } coverageBefore)
        {
            selected.Add(coverageBefore);
        }

        if (index.Rows.OfType<ScreenshotFrameRow>().LastOrDefault(row => row.TickSeq < beginTickSeq) is { } frameBefore)
        {
            selected.Add(frameBefore);
        }

        // The ticks of the 2 rows added at the start are before the range, so sort them in tick order and then continue with the rows in the range
        selected.Sort((left, right) => left.TickSeq.CompareTo(right.TickSeq));
        selected.AddRange(index.Rows.Where(row => row.TickSeq >= beginTickSeq && row.TickSeq <= endTickSeq));
        return selected;
    }
}
