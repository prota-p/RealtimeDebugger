using System.Collections.ObjectModel;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;

/// <summary>The whole of the currently accepted configuration (intent). A collection of Observation Sets keyed by id, the current set, and the `Screenshot` of each project; immutable.</summary>
/// <remarks>
/// The <see cref="ObservationSet.DefaultId"/> set always exists (if absent, it is held as an empty set; deleting it returns it to empty).
/// There is always exactly one current set, and it points to an existing set (<see cref="ObservationSet.DefaultId"/> if the target disappears). Only the rows of the current set are active.
/// `Screenshot` is permanent and outside the sets, and does not change even when the current set is switched.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
public sealed class AcceptedObservationConfiguration
{
    public static readonly AcceptedObservationConfiguration Empty = FromSets([]);

    private AcceptedObservationConfiguration(
        SortedDictionary<string, ObservationSet> sets,
        string currentSetId,
        SortedDictionary<string, ScreenshotEntry> screenshots)
    {
        sets.TryAdd(ObservationSet.DefaultId, ObservationSet.Empty(ObservationSet.DefaultId));
        Sets = new ReadOnlyDictionary<string, ObservationSet>(sets);
        CurrentSetId = sets.ContainsKey(currentSetId) ? currentSetId : ObservationSet.DefaultId;
        Screenshots = new ReadOnlyDictionary<string, ScreenshotEntry>(screenshots);
    }

    /// <summary>In ascending ordinal order of id (the order of the list).</summary>
    public IReadOnlyDictionary<string, ObservationSet> Sets { get; }

    /// <summary>Id of the current set.</summary>
    public string CurrentSetId { get; }

    /// <summary>The current set. Only the rows of this set are sent to the debuggee and evaluated.</summary>
    public ObservationSet CurrentSet => Sets[CurrentSetId];

    /// <summary>Key of a project → the intent to capture the screen of the run that runs that project. In ascending ordinal order of Key.</summary>
    public IReadOnlyDictionary<string, ScreenshotEntry> Screenshots { get; }

    /// <summary>Whether nothing is placed (only the <see cref="ObservationSet.DefaultId"/> as created, and no `Screenshot` either).</summary>
    public bool IsEmpty => Sets.Count == 1 && Sets[ObservationSet.DefaultId].IsPristine && Screenshots.Count == 0;

    public ObservationSet? TryGetSet(string setId)
        => Sets.TryGetValue(setId, out var set) ? set : null;

    /// <summary>Keeps an empty set too (only <see cref="WithoutSet"/> deletes). Does not change the current set.</summary>
    public AcceptedObservationConfiguration WithSet(ObservationSet set)
    {
        ArgumentNullException.ThrowIfNull(set);

        var sets = CopySets();
        sets[set.Id] = set;
        return new AcceptedObservationConfiguration(sets, CurrentSetId, CopyScreenshots());
    }

    /// <summary>Deleting <see cref="ObservationSet.DefaultId"/> returns it to an empty set (the heading remains). Deleting the current set makes <see cref="ObservationSet.DefaultId"/> the current set.</summary>
    public AcceptedObservationConfiguration WithoutSet(string setId)
    {
        var sets = CopySets();
        sets.Remove(setId);
        return new AcceptedObservationConfiguration(sets, CurrentSetId, CopyScreenshots());
    }

    /// <summary>Can point only to an existing set (the caller rejects a nonexistent id beforehand).</summary>
    public AcceptedObservationConfiguration WithCurrentSet(string setId)
    {
        ArgumentNullException.ThrowIfNull(setId);
        return new AcceptedObservationConfiguration(CopySets(), setId, CopyScreenshots());
    }

    /// <summary>Places the `Screenshot` of the project (replaces it if one exists).</summary>
    public AcceptedObservationConfiguration WithScreenshot(ScreenshotEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var screenshots = CopyScreenshots();
        screenshots[entry.ProjectStableKey] = entry;
        return new AcceptedObservationConfiguration(CopySets(), CurrentSetId, screenshots);
    }

    public AcceptedObservationConfiguration WithoutScreenshot(string projectStableKey)
    {
        var screenshots = CopyScreenshots();
        screenshots.Remove(projectStableKey);
        return new AcceptedObservationConfiguration(CopySets(), CurrentSetId, screenshots);
    }

    public static AcceptedObservationConfiguration FromSets(
        IEnumerable<ObservationSet> sets,
        string currentSetId = ObservationSet.DefaultId,
        IEnumerable<ScreenshotEntry>? screenshots = null)
    {
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(currentSetId);

        var dictionary = new SortedDictionary<string, ObservationSet>(StringComparer.Ordinal);
        foreach (var set in sets)
        {
            dictionary[set.Id] = set;
        }

        var screenshotDictionary = new SortedDictionary<string, ScreenshotEntry>(StringComparer.Ordinal);
        foreach (var screenshot in screenshots ?? [])
        {
            screenshotDictionary[screenshot.ProjectStableKey] = screenshot;
        }

        return new AcceptedObservationConfiguration(dictionary, currentSetId, screenshotDictionary);
    }

    private SortedDictionary<string, ObservationSet> CopySets()
        => new(Sets.ToDictionary(), StringComparer.Ordinal);

    private SortedDictionary<string, ScreenshotEntry> CopyScreenshots()
        => new(Screenshots.ToDictionary(), StringComparer.Ordinal);
}

/// <summary>Ledger snapshot that publishes the monotonically increasing Revision and the immutable Observation Configuration together. There is one Revision across all kinds.</summary>
[DomainRole(DomainRole.ValueObject)]
public sealed record ObservationConfigurationSnapshot(long Revision, AcceptedObservationConfiguration Accepted);
