namespace RealtimeDebugger.UI.Operations;

/// <summary>
/// Target of an operation (「操作は対象が持つ」 in coding-standards-ui.md「狭い画面の決まり」). The same target has the same value no matter which pane it comes from.
/// The kinds are intent (a statement and what is placed on it), group (Observation Set, `Screenshot`), place (project, file, method), and fact (value, trace event).
/// A pane only states "clicking here means this target"; <see cref="ObjectOperations"/> holds the menus and the execution of operations.
/// </summary>
internal abstract record OperationTarget;

/// <summary>Statement. What is placed on it (value recording, expressions, wait, note) is held by the row in the current set.</summary>
/// <param name="StatementId">The clicked statement (where the Focus moves).</param>
/// <param name="RowStatementId">Statement of the row to rewrite. If a row that points to the same Statement Start already exists, the statement that row names (<see cref="Projections.GutterToggle.RowStatement"/>).</param>
/// <param name="Place">Location in the focused run. null for a row of a project not in the run (go and copy are not possible).</param>
internal sealed record StatementOperationTarget(string ProjectStableKey, int StatementId, int RowStatementId, StatementPlace? Place) : OperationTarget;

/// <summary>What is placed on a statement (value recording, wait, note, expression). All are held by the statement's row, so a rewrite applies to the statement's row.</summary>
internal abstract record PlacedOperationTarget(StatementOperationTarget Statement) : OperationTarget;

internal sealed record TracepointOperationTarget(StatementOperationTarget Statement) : PlacedOperationTarget(Statement);

internal sealed record WaitpointOperationTarget(StatementOperationTarget Statement) : PlacedOperationTarget(Statement);

internal sealed record NoteOperationTarget(StatementOperationTarget Statement) : PlacedOperationTarget(Statement);

/// <summary>Expression (one of those the value recording has).</summary>
/// <param name="Expression">Text of the expression (distinguishes expressions within the row).</param>
internal sealed record ExpressionOperationTarget(StatementOperationTarget Statement, string Expression) : PlacedOperationTarget(Statement);

internal sealed record StatementPlace(Guid RunId, Guid BuildId, int FileIndex, string File, int Line);

/// <summary>Observation Set (not limited to the current set). The name, note, and rows are read from the intent.</summary>
internal sealed record ObservationSetOperationTarget(string SetId) : OperationTarget;

/// <summary>`Screenshot` of a project (one per project; captured whichever set is current).</summary>
internal sealed record ScreenshotOperationTarget(string ProjectStableKey) : OperationTarget;

/// <summary>Place (project, file, method). Holds the run and build where the Focus moves.</summary>
internal abstract record PlaceOperationTarget(Guid RunId, Guid BuildId) : OperationTarget;

/// <param name="Name">Name shown on screen (the same as in Explorer).</param>
/// <param name="ProjectStableKey">Key by which configuration names the project. null for a project without one (intent cannot be requested).</param>
/// <param name="Path">Folder of the project on the machine that built it (copied by `Copy path`).</param>
internal sealed record ProjectPlaceOperationTarget(Guid RunId, Guid BuildId, string Name, string? ProjectStableKey, string Path) : PlaceOperationTarget(RunId, BuildId);

/// <param name="Path">Relative path within the project (copied by `Copy path`; written the same way as `Copy location`).</param>
internal sealed record FilePlaceOperationTarget(Guid RunId, Guid BuildId, int FileIndex, string Path) : PlaceOperationTarget(RunId, BuildId);

/// <param name="Name">Full name (copied by `Copy name`).</param>
internal sealed record MethodPlaceOperationTarget(Guid RunId, Guid BuildId, int FileIndex, int MethodIndex, string Name) : PlaceOperationTarget(RunId, BuildId);

/// <summary>Value (a recorded value, a value read now). It is a fact, so it cannot be edited; only copying and adding to expressions are possible.</summary>
/// <param name="Statement">The statement where the value was recorded (where to add). null for a project without a key (cannot add).</param>
/// <param name="Expression">Full expression from the root. null for a value without an expression (the child that states why the member list could not be built).</param>
/// <param name="Value">Full text of the value (copied by `Copy value`). Empty for things without a value (compile rejection, before reading).</param>
/// <param name="Origin">Where the value comes from (the evaluation result of an expression, a variable of Locals, or a free expression of Inspect). Decides the mark of the heading.</param>
/// <param name="CanWatch">Whether the value can be added as an expression (a variable of Locals itself can be added too). false for a value without an expression. Whether it is already among the expressions is checked against the current set when the menu is built.</param>
/// <param name="IsSetExpression">Row of an expression in the current set (an expression row in Values). In the menu, the section of the value follows the section of the expression.</param>
/// <param name="Text">Material for viewing the full text of a string value (`View text…`). Held only by string rows of Values.</param>
/// <param name="Queries">Material for building expressions from a sequence and reading them (`Inspect last 10 elements`, `Inspect count`). Held only by rows of Values that are sequences readable now.</param>
internal sealed record ValueOperationTarget(
    StatementOperationTarget? Statement,
    string? Expression,
    string Value,
    Projections.ValueOrigin Origin,
    bool CanWatch,
    bool IsSetExpression = false,
    ValueText? Text = null,
    SequenceQueries? Queries = null) : OperationTarget;

/// <summary>Expressions built from the row of a sequence value, and the entry that reads them.</summary>
/// <param name="Last">Expression that takes the last several elements.</param>
/// <param name="Count">Expression that counts the elements. null for a sequence whose count is known (the item is not shown).</param>
/// <param name="Inspect">Puts an expression into the Inspect input and reads it. The second argument is whether to copy the elements of the resulting sequence (they are copied for the last several).</param>
internal sealed record SequenceQueries(string Last, string? Count, Func<string, bool, Task> Inspect);

/// <summary>Material for the dialog that shows the full text of a string value.</summary>
/// <param name="Held">The held text (ends with `…` if cut).</param>
/// <param name="OriginalLength">Original length when cut (only values an expression points to have it; the same for a value read now and a recorded value).</param>
/// <param name="ReadFull">Reads the full text now (only for values of a live run that an expression can point to; null if it cannot be read). Called only when a cut value is opened.</param>
internal sealed record ValueText(string Held, int? OriginalLength, Func<Task<ValueTextRead>>? ReadFull);

/// <summary>Result of reading the full text.</summary>
/// <param name="Text">The text read (ends with `…` if it was cut even at the limit). null if it could not be read.</param>
/// <param name="OriginalLength">Original length when cut at the limit.</param>
/// <param name="Problem">The reason it could not be read (a sentence). null if it was read.</param>
internal sealed record ValueTextRead(string? Text, int? OriginalLength, DateTimeOffset ReadAt, string? Problem);

/// <summary>Kind of trace event (the mark of the heading).</summary>
internal enum EventOperationKind
{
    Hit,
    Wait,
}

/// <summary>Trace event (a hit, the start or end of a wait). A trace event happens at a statement, so in the menu the statement menu follows the section of the trace event.</summary>
/// <param name="Statement">The statement where the trace event happened. null for a project without a key (the statement menu is not shown).</param>
/// <param name="RowText">The text copied by `Copy row` (the text of the visible columns, separated by tabs in column order).</param>
internal sealed record EventOperationTarget(StatementOperationTarget? Statement, EventOperationKind Kind, string RowText) : OperationTarget;
