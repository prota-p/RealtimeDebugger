namespace RealtimeDebugger.UI.Operations;

/// <summary>Groups in a menu. Listed in this order for every target (absent ones are closed up).</summary>
internal enum OperationGroup
{
    Go,
    Add,
    Edit,
    Toggle,
    Copy,
    Remove,
}

/// <summary>Kind of operation (unique by target + verb; the value of `data-operation` on the readout surface). The name on screen is <see cref="Text.IUiText.OperationLabel"/>.</summary>
internal enum OperationKind
{
    ShowInCode,
    FilterTraceLogHere,
    AddTracepoint,
    Watch,
    AddWaitpoint,
    AddNote,
    WaitLength,
    EditNote,
    EditExpression,
    ExpressionExtent,
    SkipLocals,
    RecordLocals,
    TurnTracepointOff,
    TurnTracepointOn,
    CopyLocation,
    CopyExpression,
    RemoveTracepoint,
    RemoveWaitpoint,
    RemoveNote,
    RemoveExpression,
    RemoveAllFromStatement,
    SwitchToSet,
    RenameSet,
    EditSetNote,
    DeleteSet,
    AddScreenshot,
    ScreenshotTarget,
    RemoveScreenshot,
    CopyPath,
    CopyName,
    ViewText,
    InspectLastElements,
    InspectCount,
    AddValueToWatch,
    CopyValue,
    CopyValueExpression,
    CopyRow,
}

/// <param name="IsDanger">Written contents disappear with it (request only after confirmation; the text is in the danger color). false if it only removes something without contents.</param>
internal sealed record OperationItem(OperationKind Kind, OperationGroup Group, bool IsDanger = false);

/// <param name="Headed">Whether it has a heading (mark of the target + name). Only `Remove all from this statement` at the end of the statement menu has no heading.</param>
internal sealed record OperationSection(OperationTarget Target, IReadOnlyList<OperationItem> Items, bool Headed = true);
