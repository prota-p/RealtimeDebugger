using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Observation.Application.Screenshots;

/// <summary>Result of folding, for one run, the intents of each project (`Screenshot` entries) into "one target to capture".</summary>
/// <remarks>
/// **The folding from the project dimension → the run dimension is confined to this one place**. There is one rule:
/// one per run (if the targets and sizes of the intents of the projects the run executes are all the same, all are <c>Bound</c> and there is one capture; if even one differs, all are <c>Invalid</c> and nothing is captured).
/// **Differences are never given priorities**. With first-wins, the order of the project Keys would decide the target to capture, and merely adding an intent would silently stop the capture of another intent.
/// </remarks>
/// <param name="Target">Target to capture. null if this run has no intent that can be captured.</param>
/// <param name="Encoding">Parameters of downscaling and encoding (with `longEdge` of the intent applied).</param>
/// <param name="Bound">Intents that receive the capture state as is.</param>
/// <param name="Invalid">Intents that are not captured (differing targets, targets that cannot be captured in this run).</param>
internal sealed record ScreenshotCapturePlan(
    ScreenshotTarget? Target,
    ScreenshotEncodingOptions Encoding,
    IReadOnlyList<ScreenshotCoverageKey> Bound,
    IReadOnlyList<ScreenshotCoverageKey> Invalid)
{
    public static readonly ScreenshotCapturePlan None = new(null, ScreenshotEncodingOptions.Default, [], []);

    public static ScreenshotCapturePlan For(ObservedProcess process, AcceptedObservationConfiguration accepted)
    {
        var bound = new List<ScreenshotCoverageKey>();
        var invalid = new List<ScreenshotCoverageKey>();
        ScreenshotEntry? runEntry = null;
        var conflicted = false;

        foreach (var projectStableKey in ProjectKeysOf(process))
        {
            if (!accepted.Screenshots.TryGetValue(projectStableKey, out var entry))
            {
                continue;
            }

            var key = new ScreenshotCoverageKey(process.RunId, entry.ProjectStableKey);
            if (!ScreenshotEntry.IsValidTarget(entry.Target, entry.Window))
            {
                invalid.Add(key);
                continue;
            }

            runEntry ??= entry;
            conflicted |= !IsSameTarget(runEntry, entry);
            bound.Add(key);
        }

        if (conflicted)
        {
            return None with { Invalid = [.. invalid, .. bound] };
        }

        // Return the list of Invalid even if all are Invalid. Not capturing and "having no judgment" are different
        if (runEntry == null)
        {
            return None with { Invalid = invalid };
        }

        // A process target is captured only by the process id the debugger confirmed for the connection, never by the id the run declares:
        // a false id would choose the window of another application, and an id of another machine would choose an unrelated process of this PC.
        // In a run without it (a pid that cannot be read as in WebAssembly, a relay, another machine), return the intent as Invalid instead of silently not capturing.
        if (runEntry.Target == ScreenshotTargetKind.Process && process.ConfirmedProcessId is null)
        {
            return None with { Invalid = [.. invalid, .. bound] };
        }

        return new ScreenshotCapturePlan(
            ToTarget(runEntry, process.ConfirmedProcessId.GetValueOrDefault()), ScreenshotEncodingOptions.ForLongEdge(runEntry.LongEdge), bound, invalid);
    }

    /// <summary>Whether a target named from outside (the preview of a candidate) is one that capturing would open: a `process` target only for a process id confirmed for a connected run.</summary>
    /// <remarks>The process id of a preview request comes from what the run declared, so it gets the same judgment as capturing.</remarks>
    public static bool IsCapturable(ScreenshotTarget target, IEnumerable<ObservedProcess> connected)
        => target.Kind != ScreenshotTargetKind.Process || connected.Any(process => process.ConfirmedProcessId == target.ProcessId);

    /// <summary>Ascending ordinal order of the Keys (determines the order of judgment).</summary>
    private static SortedSet<string> ProjectKeysOf(ObservedProcess process)
        => process.Projects.Values
            .Select(project => project.ProjectStableKey)
            .Where(key => key.Length > 0)
            .Aggregate(new SortedSet<string>(StringComparer.Ordinal), (keys, key) => { keys.Add(key); return keys; });

    private static bool IsSameTarget(ScreenshotEntry left, ScreenshotEntry right)
        => left.Target == right.Target
            && Equals(left.Window, right.Window)
            && ScreenshotEncodingOptions.ForLongEdge(left.LongEdge) == ScreenshotEncodingOptions.ForLongEdge(right.LongEdge);

    /// <summary>Turns an intent (which has no process id) into a capture target using the Run Summary of this run.</summary>
    private static ScreenshotTarget ToTarget(ScreenshotEntry entry, int processId) => entry.Target switch
    {
        ScreenshotTargetKind.Process => ScreenshotTarget.Process(processId),
        ScreenshotTargetKind.Window => ScreenshotTarget.OfWindow(entry.Window!),
        _ => ScreenshotTarget.Desktop,
    };
}
