using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.UI.Projections;

/// <summary>What `Screen` / `Plugin Track` is drawing (the value of `data-screenshot-state`).</summary>
/// <remarks>
/// The vocabulary is held by ui/problems.md「問題の表示 &gt; `data-*` の語彙」.
/// While there is no screen in LIVE (no intent, not being captured), the coverage is shown
/// (<see cref="Capturing"/> / <see cref="Minimized"/> / <see cref="NotCovered"/> / <see cref="Invalid"/> / <see cref="NoIntent"/>.
/// <see cref="NoRun"/> if no run is selected).
/// Recording copies the as-of answer as is (<see cref="Frame"/> / <see cref="NotCovered"/> / <see cref="BeforeFirst"/> / <see cref="NotIncluded"/>).
/// </remarks>
public enum ScreenshotState
{
    /// <summary>LIVE: capturing.</summary>
    Capturing,

    /// <summary>LIVE: the target window is minimized (resumes when restored).</summary>
    Minimized,

    /// <summary>LIVE: capture is not established now (no matching window) / Recording: the tick is in an interval where capture was not established.</summary>
    NotCovered,

    /// <summary>LIVE: there are only entries that are not captured (the second or later of a project, a duplicate id, inconsistent with the run's target).</summary>
    Invalid,

    /// <summary>LIVE: no project of this run has a `Screenshot` intent.</summary>
    NoIntent,

    /// <summary>The Focus has no run (no run is selected, none has connected yet). There is nothing to ask for coverage.</summary>
    NoRun,

    /// <summary>No screen at or before this tick remains (before the head of the rolling window / before the recorded range).</summary>
    BeforeFirst,

    /// <summary>The Opened Recording does not include screens.</summary>
    NotIncluded,

    /// <summary>Captured but cannot be read (the index is broken or too large, or the image of the tick cannot be read). Kept separate from "was not capturing" and "before the window".</summary>
    Unreadable,

    /// <summary>LIVE: this debugger cannot capture the screen (no capture implementation, no output location, capture has stopped). The reason is <see cref="ScreenshotDetail.Availability"/>.</summary>
    Unavailable,

    /// <summary>There is a screen.</summary>
    Frame,
}

/// <summary>The display content of `Screen`. <see cref="ImageDataUri"/> is set only for <see cref="ScreenshotState.Frame"/>.</summary>
/// <param name="TickSeq">The tick of the `Screenshot Frame` being drawn (not the tick of the Focus, but the tick of the one found as-of).</param>
/// <param name="At">The real time at which that one was captured.</param>
/// <param name="TargetTitle">The title of the window resolved in LIVE (null if unresolved or in Recording).</param>
/// <param name="Availability">The reason it cannot capture in LIVE (only for <see cref="ScreenshotState.Unavailable"/>).</param>
/// <param name="UnreadableLines">The number of lines that could not be read in the run's index (if not 0, it is added that the answer may differ by the missing lines).</param>
public sealed record ScreenshotDetail(
    ScreenshotState State,
    ulong? TickSeq,
    DateTimeOffset? At,
    string? ImageDataUri,
    string? TargetTitle = null,
    ScreenshotCaptureAvailability? Availability = null,
    int UnreadableLines = 0);

/// <summary>One image of the `Plugin Track` (thumbnail type). <paramref name="Column"/> is the column number from the head of the visible range.</summary>
public readonly record struct ScreenshotTile(ulong TickSeq, int Column, string ImageDataUri);

/// <summary>The display content of the `Plugin Track` (for the visible range). Not a sequence of int samples (<c>TimelineTrack</c>), but the form of column → row reference.</summary>
/// <param name="ColumnCount">The number of columns in the visible range (the width of the band. Thumbnails are absolutely positioned, so the container cannot get its width by itself).</param>
public sealed record ScreenshotTrackView(int ColumnCount, IReadOnlyList<ScreenshotTile> Tiles);

/// <summary>The mapping from `Screenshot Frame` / `Screenshot History` + the mode of the Focus → the display content of `Screen` / `Plugin Track`. Pure functions.</summary>
/// <remarks>
/// Images come from the store as bytes (the UI does not know file paths. ui/overview.md「プラグインの拡張点」), so
/// the conversion to a data URI is done here. Only the one image of `Screen` is assembled at full size; the track touches only thumbnails.
/// </remarks>
internal static class ScreenshotProjection
{
    /// <summary>When the Focus has no run (right after startup, no run selected). There is nothing to ask for coverage, so it is distinguished from "no intent".</summary>
    public static readonly ScreenshotDetail NoRunInLive = new(ScreenshotState.NoRun, null, null, null);

    /// <summary>Capture is fixed to JPEG (the bytes of a `Screenshot Frame` are the output of WinRT's JPEG encoding. module-structure.md「WindowsScreenCapture（外部観測の Windows 実装）」).</summary>
    private const string JpegDataUriPrefix = "data:image/jpeg;base64,";

    /// <summary>The `Screenshot Coverage` of the run of the Focus → the coverage in LIVE (shows, while there is no screen, whether it is being captured and why not).</summary>
    /// <remarks>
    /// There is one capture per run, so the current values of project × entry are folded into the run dimension. The priority is
    /// `Capturing` → `Minimized` → `Unbound` → `Invalid`, and "no intent" if there are no entries at all.
    /// **The case where the intent is on a project outside the run of the Focus also comes here** (the run has no coverage at all).
    /// </remarks>
    public static ScreenshotDetail Live(IEnumerable<ScreenshotCoverage> coverage, ScreenshotCaptureAvailability availability = ScreenshotCaptureAvailability.Available)
    {
        // In a debugger that cannot capture, capture does not start even if there is an intent. Say first that it cannot capture (a lamp), so it is not read as "no intent" or "no window"
        if (availability != ScreenshotCaptureAvailability.Available)
        {
            return new ScreenshotDetail(ScreenshotState.Unavailable, null, null, null, Availability: availability);
        }

        ScreenshotCoverage? minimized = null;
        var hasUnbound = false;
        var hasInvalid = false;

        foreach (var entry in coverage)
        {
            switch (entry.State)
            {
                case ScreenshotCoverageState.Capturing:
                    return new ScreenshotDetail(ScreenshotState.Capturing, null, null, null, NullIfEmpty(entry.TargetTitle));
                case ScreenshotCoverageState.Minimized:
                    minimized ??= entry;
                    break;
                case ScreenshotCoverageState.Unbound:
                    hasUnbound = true;
                    break;
                default:
                    hasInvalid = true;
                    break;
            }
        }

        if (minimized is { } m)
        {
            return new ScreenshotDetail(ScreenshotState.Minimized, null, null, null, NullIfEmpty(m.TargetTitle));
        }

        if (hasUnbound)
        {
            return new ScreenshotDetail(ScreenshotState.NotCovered, null, null, null);
        }

        // No coverage at all = no project of this run has an intent (also here when the intent is on a project outside the run).
        return new ScreenshotDetail(hasInvalid ? ScreenshotState.Invalid : ScreenshotState.NoIntent, null, null, null);
    }

    /// <summary>The as-of answer for tick T → the display content of `Screen`.</summary>
    /// <remarks>`NoHistory` falls into "this Recording does not include screens" (LIVE's "no intent" does not come here).</remarks>
    /// <param name="previous">The content shown now. If the answer is the same image, returns this without assembling the data URI again.</param>
    public static ScreenshotDetail Detail(ScreenshotAsOf asOf, ScreenshotDetail? previous = null)
    {
        if (asOf is { Status: ScreenshotAsOfStatus.Available, Frame: { } frame })
        {
            if (previous is { State: ScreenshotState.Frame } shown && shown.TickSeq == frame.TickSeq && shown.At == frame.At
                && shown.UnreadableLines == asOf.UnreadableLines)
            {
                return shown;
            }

            return new ScreenshotDetail(ScreenshotState.Frame, frame.TickSeq, frame.At, DataUri(frame.Image), UnreadableLines: asOf.UnreadableLines);
        }

        var state = asOf.Status switch
        {
            ScreenshotAsOfStatus.NotCovered => ScreenshotState.NotCovered,
            ScreenshotAsOfStatus.BeforeWindow => ScreenshotState.BeforeFirst,
            ScreenshotAsOfStatus.Unreadable => ScreenshotState.Unreadable,
            // The run has no history = this Recording does not include screens (the context corresponding to live's "no intent" does not come here).
            _ => ScreenshotState.NotIncluded,
        };

        return new ScreenshotDetail(state, null, null, null, UnreadableLines: asOf.UnreadableLines);
    }

    /// <summary>The `Screenshot History` of the visible range → the display content of the `Plugin Track` (a thumbnail in each column that has a `Screenshot Frame`).</summary>
    /// <remarks>
    /// The `Screenshot Coverage` rows are not used. An interval that was not captured is readable as "no thumbnail" (ui/overview.md「プラグインの拡張点」. Boundaries are not drawn).
    /// At a zoom where several rows fold into one column, the as-of of the column (the last image) remains.
    /// </remarks>
    /// <param name="previous">The display content of the previous visible range. Thumbnails of ticks before <paramref name="carriedBefore"/> are reused from here.</param>
    /// <param name="carriedBefore">The first tick of <paramref name="history"/>. From here on, placed from <paramref name="history"/>.</param>
    public static ScreenshotTrackView Track(
        ScreenshotHistory? history,
        ulong from,
        ulong to,
        int ticksPerColumn,
        int columnCount,
        ScreenshotTrackView? previous = null,
        ulong carriedBefore = 0)
    {
        var tiles = new List<ScreenshotTile>();

        void Place(ulong tickSeq, string image)
        {
            var column = TimelineProjection.ColumnOf(tickSeq, from, to, ticksPerColumn);
            if (tiles.Count > 0 && tiles[^1].Column == column)
            {
                tiles[^1] = new ScreenshotTile(tickSeq, column, image);
                return;
            }

            tiles.Add(new ScreenshotTile(tickSeq, column, image));
        }

        if (previous is not null)
        {
            foreach (var tile in previous.Tiles)
            {
                if (tile.TickSeq >= from && tile.TickSeq < carriedBefore)
                {
                    Place(tile.TickSeq, tile.ImageDataUri);
                }
            }
        }

        if (history is not null)
        {
            foreach (var frame in history.Frames)
            {
                if (frame.TickSeq >= from && frame.TickSeq <= to && frame.TickSeq >= carriedBefore)
                {
                    Place(frame.TickSeq, DataUri(frame.Image));
                }
            }
        }

        return new ScreenshotTrackView(columnCount, tiles);
    }

    /// <summary>If the window is unresolved, the title of the `Screenshot Coverage` comes as an empty string. The display treats it the same as "none".</summary>
    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    /// <summary>The bytes of an image → a data URI that the browser can draw as is (arrives on the render diff. There is no HTTP endpoint for serving images).</summary>
    public static string DataUri(ReadOnlyMemory<byte> image) =>
        string.Concat(JpegDataUriPrefix, Convert.ToBase64String(image.Span));
}
