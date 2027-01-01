# tests/Unit — unit tests (+ contracts)

The layer that makes the code of 1 module real, and makes processes, communication, time and files fake. The meaning of the layers and how to choose one are in [testing.md](../../docs/ja/development/testing.md). Only the practices for writing unit tests are written here.

## Locations

- `<module>/<feature>/` (e.g. `Observation/ObservationConfiguration/`, `UI/Code/`). Match the name of the feature to the feature folder in src where the target type is placed
- Builders and fakes used only within a module go in `<module>/Support/`. Those also used by Integration and Benchmarks go in [tests/Fixtures](../Fixtures/)
- Do not use debuggees or Harness (starting processes, CDP). If a process is needed, it is an integration test
- The allocation guards of the hot path are also here (they are stable in Release too, so they run every time). Time benchmarks are in `tests/Benchmarks`

## Namespaces hide product names

A test namespace contains the names of the product, as in `RealtimeDebugger.Tests.Unit.UI.Screenshots`, so C# name lookup (surrounding namespaces before usings) sometimes hides a product name. It always shows up as a compile error, so when you hit it, fix it on the spot.

- Write a reference that starts from a module name (`Protocol.Messages.X`) from `RealtimeDebugger.`
- If a method brought in with `using static` has the same name as a sibling namespace (`Screenshots(...)` and `Unit.UI.Screenshots`), qualify it with the type name
- On the test side, do not make a type with the same name as a product type or as the end of a namespace (the type on the test side is chosen silently)

## bUnit (UI parts and panes)

- bUnit also has a `TestContext`, which collides with that of xUnit v3. Write the xUnit one as `Xunit.TestContext.Current`
- No redraws run in unit tests, so a plain `.Click()` is fine for clicks (for integration tests, where live redraws run, see [the Integration README](../Integration/README.md))
- `VirtualizedList` draws every row under bUnit, because nothing measures the height of the container (the number of visible rows is unrelated to the dimensions of a real browser). To check the range it draws, give the measurement as the return value of its JS module (`VirtualizedListTests`). **Check the coverage of rows in the output of the projection, not in the DOM**

## Reproduce async races deterministically

- When reproducing an order violation, do not use `Task.Delay` or a short timeout as a means of synchronization. Replace the Application port with a fake that can be stopped, and start the competing operation after waiting with a `TaskCompletionSource` for "the preceding operation reached the boundary"
- **A negative check does not prove that waiting has started**. "It has not completed yet" cannot tell "waiting" from "has not started waiting yet". Confirm the start of the wait with a positive signal (an event, call count or registration state that shows the boundary was reached), and then release. Limit a negative check to pinning "it has not been released" in the interval where the start has been confirmed
- For the limit of waiting for a signal (a safeguard so as not to hang when it does not come) and the limit of waiting for bUnit rendering, use `UnitTimeouts`; do not write them per test
- With several waiters, release after observing that all of them have started (give the signal the identity of the waiter or the expected count)
- A test double does not poll a shared list periodically; have it wait with a signal (it can proceed the moment it arrives)
- Also place a case where cancellation undoes the stop, and pin that the gate is released in `finally` and the operations that follow can complete
- Do not make the lifecycle of persistence depend on real files and real time. Make the store and `TimeProvider` fakes, fire a manual timer explicitly, and pin the convergence of the debounce, the flush at stop, the rejection of callbacks after the stop, and failures becoming state. For restoring across real files and a restart, only 1 integration test

## Check by round trip (the "round trip" of contracts)

For a form whose producer and reader are in different modules (the messages of the Envelope), connect the producer's conversion → the product's codec → the reader's receiver in one line, and check that the values read have the same meaning as the input (`Contract/Protocol/`).

- Fill every field of the producer's input with a value other than its default (including nested value trees, multiple items, and boundary values). A field with its default value goes unnoticed even if it is dropped
- For an enum that crosses the wire, round-trip all values of the producer (list them with `Enum.GetValues`, and take values with the same name on both sides as the same meaning). A value added on only one side turns red here
- For a field the reader has no conversion for, check it in the way the receiver reads it (bit position → statement id, and so on)
- Do not delete the tests of one side's conversion (failure branches and details are not covered by the round trip)

## Pin with expected value files ("pinning" of contracts, large outputs)

Pin conversions with large outputs (IL plans, projections) and the forms of files and bodies read from outside (settings files, Recordings, the Control API) with expected value files that humans can read. The comparison is done by [ExpectedFile](Support/ExpectedFile.cs).

- Place expected value files in `Expected/` next to the target, and build the path from `tests/Unit/` with `ExpectedFile.PathOf`
- `ExpectedFile.AssertMatches` compares with the line breaks of both sides aligned to `\n`; if they differ it writes `*.actual.*` next to the expected value (compare with a diff tool. Git ignores it), and if they match it deletes it. It also writes `*.actual.*` when there is no expected value file, so the first time, read and check that before copying it
- Make the form readable as a specification in review, for example 1 element per line with an excerpt of the source. Fix values that change by machine, such as times, time zones and absolute paths, through the input, or leave them out of the output
- Treat expected value files as generated output, and explain the diff in review when you change them
- To pin the reading side, such as the JSON of a request, read the expected value file with `ExpectedFile.Read` and check that it goes into each field
