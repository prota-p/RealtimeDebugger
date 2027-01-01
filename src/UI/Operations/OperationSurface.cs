using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.UI.Operations;

/// <summary>The popover shown now (one per window). Except for the dialog for choosing the target of a `Screenshot`, a popover without a backdrop shown near the clicked position.</summary>
/// <param name="Origin">The pane that opened the popover. If a request from here fails, the notice bar of this pane says so.</param>
/// <param name="X">The clicked position (window coordinates).</param>
internal abstract record OperationSurface(OperationTarget Target, RequestOrigin Origin, double X, double Y);

/// <summary>Menu of operations (a sequence of sections per target).</summary>
/// <param name="EditInPlace">If the place where the menu was opened can edit the text in an input in place, starts editing and returns true (`Edit…`, `Rename…`; the kind of operation tells which text to edit). If null or false, it is edited in a nearby popover.</param>
internal sealed record MenuSurface(OperationTarget Target, IReadOnlyList<OperationSection> Sections, Func<OperationTarget, OperationKind, bool>? EditInPlace, RequestOrigin Origin, double X, double Y)
    : OperationSurface(Target, Origin, X, Y);

/// <summary>The add/edit popover (one input: an expression, a note, or the name or note of a set).</summary>
/// <param name="Kind">The operation performed on commit.</param>
/// <param name="Initial">Initial text of the input (when editing).</param>
internal sealed record TextSurface(OperationTarget Target, OperationKind Kind, string Initial, RequestOrigin Origin, double X, double Y) : OperationSurface(Target, Origin, X, Y);

/// <summary>The popover for the length of a wait (`∞`, milliseconds).</summary>
internal sealed record WaitSurface(OperationTarget Target, string Initial, RequestOrigin Origin, double X, double Y) : OperationSurface(Target, Origin, X, Y);

/// <summary>The popover for choosing expressions (`Watch…`). Which expressions exist is read from the row in the current set even while it is open (it changes only after the fact comes around back).</summary>
/// <param name="Locals">Names of the Locals of the statement (names in the Map; the same order as Locals in Values for a statement not yet hit). Empty for a statement whose Map cannot be looked up.</param>
internal sealed record WatchSurface(OperationTarget Target, IReadOnlyList<string> Locals, RequestOrigin Origin, double X, double Y) : OperationSurface(Target, Origin, X, Y);

/// <summary>The popover for the extent of an expression (`Extent…`; inputs `Elements`, `Depth`, `Chars`). The current extent is read from the row in the current set even while it is open.</summary>
internal sealed record ExtentSurface(OperationTarget Target, string Expression, RequestOrigin Origin, double X, double Y) : OperationSurface(Target, Origin, X, Y);

/// <summary>The confirm popover (when written contents disappear with it).</summary>
/// <param name="Count">Number of things that disappear together (expressions, rows). The drawing side builds the confirmation sentence from the kind and the count.</param>
/// <param name="Name">Name of the thing to remove (Observation Set). null for things not stated by name.</param>
internal sealed record ConfirmSurface(OperationTarget Target, OperationKind Kind, int Count, string? Name, RequestOrigin Origin, double X, double Y) : OperationSurface(Target, Origin, X, Y);

/// <summary>The dialog for viewing the full text of a string value (with a backdrop; long text is read, so it is shown large in the center of the window).</summary>
/// <param name="View">The text shown now and its character count. When the full text has been read, it is replaced with the dialog of the text read.</param>
internal sealed record TextViewSurface(ValueOperationTarget Value, ValueTextView View, RequestOrigin Origin) : OperationSurface(Value, Origin, 0, 0);

/// <summary>What the full-text dialog shows.</summary>
/// <param name="Text">The text to show (excluding the `…` at the cut).</param>
/// <param name="Total">Original length when cut. null if unknown.</param>
/// <param name="IsCut">The text shown is not the whole value.</param>
/// <param name="IsReading">Reading the full text.</param>
/// <param name="ReadAt">For a value read now, the time it was read. null for held text (a recorded value, a value read before).</param>
/// <param name="Note">The reason why it is cut but cannot be read, or could not be read.</param>
internal sealed record ValueTextView(string Text, int? Total, bool IsCut, bool IsReading, DateTimeOffset? ReadAt, ValueTextNote? Note);

/// <summary>The reason attached to the full-text dialog. The drawing side builds the wording (Object Operations hold no wording).</summary>
internal abstract record ValueTextNote;

/// <summary>A value that is cut but cannot be read now (the run has ended, or no expression can point to it).</summary>
internal sealed record ValueTextCannotRead : ValueTextNote;

/// <summary>The sentence of the reason it could not be read, returned by the reading entry (the pane).</summary>
internal sealed record ValueTextReadProblem(string Text) : ValueTextNote;

/// <summary>The reading entry threw.</summary>
internal sealed record ValueTextReadThrew(string Message) : ValueTextNote;

/// <summary>The dialog for choosing the target of a `Screenshot` (with a backdrop; chosen from a list of windows, so it is shown in the center of the window). When adding, <paramref name="Existing"/> is null.</summary>
/// <param name="Windows">Window candidates at the time of opening (a query to the OS; read again on every opening).</param>
internal sealed record ScreenshotSurface(ScreenshotOperationTarget Screenshot, ScreenshotEntry? Existing, IReadOnlyList<TopLevelWindow> Windows, RequestOrigin Origin)
    : OperationSurface(Screenshot, Origin, 0, 0);
