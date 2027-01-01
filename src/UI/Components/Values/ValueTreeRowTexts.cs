using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.UI.Components.Values;

/// <summary>Texts of <see cref="VariableTreeView"/> for sequence rows and rows that no expression can point to (the part has no injection, so the pane passes them from <c>IUiText</c>).</summary>
/// <param name="SequenceStatus">Text of the status row.</param>
/// <param name="SequenceThrew">Text of the failure row when enumeration threw (receives the reason).</param>
/// <param name="NotEnumeratedTooltip">Hover of the status row of a sequence not enumerated.</param>
/// <param name="AtMaxTooltip">Hover of the status row when shown up to the limit.</param>
/// <param name="CountTooltip">Hover of the count input.</param>
/// <param name="ReadLabel">Button that rereads with the count in the count input.</param>
/// <param name="ReadTooltip">Hover of that button.</param>
/// <param name="RawViewTooltip">Hover of the `Raw view` group.</param>
/// <param name="RecordedTooltip">Hover of the status row of a recorded sequence.</param>
public sealed record ValueTreeRowTexts(
    Func<SequenceStatusRow, string> SequenceStatus,
    Func<string, string> SequenceThrew,
    string NotEnumeratedTooltip,
    string AtMaxTooltip,
    string CountTooltip,
    string ReadLabel,
    string ReadTooltip,
    string RawViewTooltip,
    string RecordedTooltip);
