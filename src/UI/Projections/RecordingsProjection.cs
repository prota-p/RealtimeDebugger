using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.UI.Projections;

/// <summary>A run within one row of the Recordings list (the display name and the length of the record).</summary>
/// <param name="Duration">The length in real time. null if the index does not carry it (then the row tells the length by <paramref name="TickCount"/>).</param>
public sealed record RecordingRunRow(Guid RunId, string Label, ulong TickCount, TimeSpan? Duration = null);

/// <summary>The first and the last screen of a Recording as drawn in its row (data URIs of the small images).</summary>
/// <param name="Last">null if the run carries only one image.</param>
/// <param name="OtherRuns">Number of other runs of the Recording that carry images too (their images are not drawn).</param>
public sealed record RecordingPreviewImages(string First, string? Last, int OtherRuns);

/// <summary>One project that Freeze did not include in the Recording (shown in the title of the row's mark).</summary>
public sealed record RecordingNotFrozenRow(string RunLabel, string ProjectName, RecordingNotFrozenReason Reason);

/// <summary>One row of the Recordings list. A Recording whose index cannot be read has the reason in <see cref="Unreadable"/>, and its freeze time and runs are unknown (cannot be opened. A lamp).</summary>
/// <param name="IsOpened">Loaded (the store of this Viewpoint has the snapshot).</param>
/// <param name="IsViewing">Being viewed now (the read source of the Focus is this Recording). Only a loaded row can have it set.</param>
/// <param name="NotFrozen">The projects Freeze did not include (also includes Empty = those with no records in the window. The mark is shown only by <see cref="HasMissingProjects"/>).</param>
/// <param name="HasScreenshots">The Recording carries `Screenshot` images (from the index; known without reading the images).</param>
/// <param name="Preview">The first and the last screen. null until read, and for a Recording without images.</param>
/// <param name="IsNew">Saved since the list was last opened in this window (the pane decides).</param>
public sealed record RecordingRow(
    string RecordingId,
    DateTimeOffset? FrozenAt,
    string? Note,
    IReadOnlyList<RecordingRunRow> Runs,
    bool IsOpened,
    bool IsViewing = false,
    UnreadableRecordingReason? Unreadable = null,
    IReadOnlyList<RecordingNotFrozenRow>? NotFrozen = null,
    bool HasScreenshots = false,
    RecordingPreviewImages? Preview = null,
    bool IsNew = false)
{
    /// <summary>Can be chosen for deletion: not the one this window has loaded, and not one being written (one that cannot be opened can be deleted).</summary>
    public bool CanDelete => !IsOpened && Unreadable != UnreadableRecordingReason.Writing;

    /// <summary>There is a project that was not included as a loss (Empty = one with no records in the window is not a loss, so it is not counted).</summary>
    public bool HasMissingProjects => NotFrozen?.Any(project => project.Reason != RecordingNotFrozenReason.Empty) == true;
}

/// <summary>The mapping from the copy of the Recording list + the Opened Recording + the Recording being viewed → the rows of the Recordings list. Newer ones on top.</summary>
/// <remarks>The length is the real time in the index. An index written before it carried the times has only the tick ranges (per run, the union of the ranges of its projects), and the row then tells the number of ticks.</remarks>
internal static class RecordingsProjection
{
    /// <remarks>A Recording whose index cannot be read is not silently dropped either; it is listed after the readable ones with only its name and reason.</remarks>
    /// <param name="previews">The first and last images read so far, by Recording id (the pane reads them after the list is shown).</param>
    public static IReadOnlyList<RecordingRow> Build(
        IReadOnlyList<RecordingSummary> recordings,
        IReadOnlyList<UnreadableRecording> unreadable,
        string? openedRecordingId,
        string? viewingRecordingId,
        IReadOnlyDictionary<string, RecordingPreviewImages>? previews = null,
        IReadOnlySet<string>? newRecordingIds = null)
    {
        var rows = new List<RecordingRow>(recordings.Count + unreadable.Count);
        for (var i = recordings.Count - 1; i >= 0; i--)
        {
            var recording = recordings[i];
            var runs = new List<RecordingRunRow>(recording.Runs.Count);
            var notFrozen = new List<RecordingNotFrozenRow>();
            foreach (var run in recording.Runs)
            {
                var label = LabelOf(run);
                runs.Add(new RecordingRunRow(run.RunId, label, TickCountOf(run), run.Duration));
                notFrozen.AddRange(run.NotFrozen.Select(project => new RecordingNotFrozenRow(label, project.ProjectName, project.Reason)));
            }

            var isOpened = string.Equals(recording.RecordingId, openedRecordingId, StringComparison.Ordinal);
            var isViewing = isOpened && string.Equals(recording.RecordingId, viewingRecordingId, StringComparison.Ordinal);
            rows.Add(new RecordingRow(
                recording.RecordingId, recording.FrozenAt, recording.Note, runs, isOpened, isViewing, NotFrozen: notFrozen,
                HasScreenshots: HasScreenshots(recording),
                Preview: previews?.GetValueOrDefault(recording.RecordingId),
                IsNew: newRecordingIds?.Contains(recording.RecordingId) == true));
        }

        foreach (var recording in unreadable)
        {
            rows.Add(new RecordingRow(recording.RecordingId, FrozenAt: null, Note: null, Runs: [], IsOpened: false, Unreadable: recording.Reason));
        }

        return rows;
    }

    public static bool HasScreenshots(RecordingSummary recording) => recording.Runs.Any(run => run.ScreenshotFrames > 0);

    /// <summary>The images of a preview as data URIs (the same form as the thumbnails of `Screen`).</summary>
    public static RecordingPreviewImages Images(RecordingPreview preview) =>
        new(ScreenshotProjection.DataUri(preview.First.Image), preview.Last is { } last ? ScreenshotProjection.DataUri(last.Image) : null, preview.OtherRunsWithScreenshots);

    // The label takes priority, otherwise the process name (the same priority as the live RunState.DisplayName. The index has no entry assembly name).
    private static string LabelOf(RecordingRunSummary run) => string.IsNullOrEmpty(run.UserLabel) ? run.ProcessName : run.UserLabel;

    private static ulong TickCountOf(RecordingRunSummary run)
    {
        if (run.Projects.Count == 0)
        {
            return 0;
        }

        var from = ulong.MaxValue;
        ulong to = 0;
        foreach (var project in run.Projects)
        {
            from = Math.Min(from, project.FromTickSeq);
            to = Math.Max(to, project.ToTickSeq);
        }

        return to >= from ? to - from + 1 : 0;
    }
}
