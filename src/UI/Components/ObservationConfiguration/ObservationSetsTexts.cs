using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.UI.Components.ObservationConfiguration;

/// <summary>Bundle of texts the parent (pane) passes to the parts of the observation sets pane (heading, row, always-on item). The parts do not know where the texts come from (<c>IUiText</c>).</summary>
/// <remarks>Names match the same texts in <c>IUiText</c>. The pane creates it only once and passes the same one to all parts.</remarks>
public sealed record ObservationSetsTexts(
    string OperationMoreTooltip,
    string HeatTooltip,
    string ScreenshotItemLabel,
    string ScreenshotEditTooltip,
    string ScreenshotNotInRun,
    string SetNameTooltip,
    string SetChooseTooltip,
    string CurrentSetTooltip,
    Func<int, string> SetContents,
    Func<int, string> SetProblemsTooltip,
    Func<ObservationConfigurationKind, string> GutterAddTooltip,
    Func<ObservationConfigurationKind, GutterTone, string> GutterHint,
    Func<TimeSpan, string> RowWaitLength,
    Func<ObservationConfigurationEntryBindingStatus, string> BindingStatusLabel,
    Func<ObservationConfigurationEntryBindingStatus, string> ScreenshotStatusLabel,
    Func<ObservationConfigurationUnjudged, string> UnjudgedLabel,
    Func<ObservationConfigurationBuildSpread, string> BindingBuildSpread,
    Func<TraceValueExpressionCompilationResult, string> CompilationFeedbackText,
    string RowNotePlaceholder,
    string RowNoteLabel,
    Func<HeldMarker, string> HeldTooltip);
