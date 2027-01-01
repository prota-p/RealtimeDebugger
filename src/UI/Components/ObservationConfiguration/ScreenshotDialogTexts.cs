using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;

namespace RealtimeDebugger.UI.Components.ObservationConfiguration;

/// <summary>Texts of <see cref="ScreenshotDialog"/> (parts have no injection, so the pane passes them from <c>IUiText</c>).</summary>
public sealed record ScreenshotDialogTexts(
    string Title,
    Func<ScreenshotTargetKind, string> KindDescription,
    string TitlePlaceholder,
    string TitleTooltip,
    Func<string, string> ProcessNote,
    string NoWindows,
    string CurrentTooltip,
    string PickWindow,
    string NoProcess,
    Func<ScreenshotPreviewStatus, string> PreviewStatus,
    string UseLabel,
    string UseTooltip,
    string NoneDescription,
    string NonePreview,
    string NoneUseTooltip);
