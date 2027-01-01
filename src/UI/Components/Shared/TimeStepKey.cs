namespace RealtimeDebugger.UI.Components.Shared;

/// <summary>One press of a key for stepping in time (caught by <see cref="ShortcutKeys"/>).</summary>
/// <param name="Forward">true to go forward (`→`).</param>
/// <param name="Coarse">true to move by a large step (`Shift`).</param>
public readonly record struct TimeStepKey(bool Forward, bool Coarse);
