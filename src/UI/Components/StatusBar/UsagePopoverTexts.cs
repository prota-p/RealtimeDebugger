using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.UI.Components.StatusBar;

/// <summary>Bundle of texts the parent (status bar) passes to the usage popover (a part). The part does not know where texts come from (<c>IUiText</c>).</summary>
/// <remarks>Names are aligned to the same texts in <c>IUiText</c>.</remarks>
public sealed record UsagePopoverTexts(
    string UsageLabel,
    Func<string, string> UsageTitle,
    Func<double, string> UsageWindow,
    string UsageSubtitle,
    string UsageEmpty,
    Func<UsageGroup, string> UsageGroupName,
    Func<UsageGroup, string> UsageGroupNote,
    Func<UsageKind, string> UsageMeterName,
    Func<UsageKind, string> UsageMeterTooltip,
    Func<int, string> UsagePercent,
    Func<UsageMeter, UsageKind, string> UsageAmount,
    string UsageNone,
    string UsageBusiestThread,
    Func<UsageThreadLine, string> UsageBusiestThreadValue,
    string UsageBusiestThreadTooltip,
    string UsageSendCycle,
    Func<UsageCycleLine, string> UsageSendCycleValue,
    string UsageSendCycleTooltip,
    string UsageScreen,
    string UsageScreenTooltip,
    string UsageFiles,
    string UsageFilesTooltip,
    Func<UsageSeekBackLine, string> UsageScreenSpan,
    Func<long, long, string> UsageMemory,
    Func<UsageFilesLine, string> UsageFilesSpan,
    string UsageFilesShortenedBySize,
    string UsageHitsColumn,
    string UsageDataColumn,
    string UsageTimeColumn,
    Func<UsageStatementRow, string> UsageStatementTooltip,
    string UsageUnknownPlace,
    Func<long, string> UsageDuration,
    Func<UsageStatementRow, string> UsageTimeTooltip,
    string UsageDetailToggle,
    string UsageLocals);
