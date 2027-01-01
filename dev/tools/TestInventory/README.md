# TestInventory — the inventory list of the tests

Lists "layer, feature, and what is asserted" for each test. It is material for a first draft when looking for tests that pin the same fact in several layers (judged by the rules for choosing in testing.md); it does not make the judgement itself.

```bash
dotnet dev.cs test                                 # Run all tests first (the list is made from xUnit's results)
dotnet run --project dev/tools/TestInventory       # summary.md and tests.tsv in artifacts/test-inventory/
```

- **What it is made from**: the enumeration of the tests, the number of cases a `[Theory]` expands to, the time taken, explicit (listed as `NotRun` without running) and traits are taken from the xUnit results that `dotnet dev.cs test` writes to `artifacts/test-logs/*.xml`. The source is opened only to read "what is asserted", as syntax only (it is not compiled)
- **Freshness of the results**: the date and time of the results are printed at the head of the output. The number of tests whose source could not be found (the test was deleted or renamed after the results) is printed, so if any appear, run all tests again. After `--unit`, integration and real environment are missing
- **Layer and feature**: layer = the project (for Platforms, down to the layer folder inside), feature = the last folder name inside the project. A feature whose names do not match, such as `Unit/UI/Recordings` and `Integration/Recording`, becomes separate rows. Governance (Architecture) is a gate outside the layers, so it appears only in the counts and is left out of the feature table
- **The 3 columns of what is asserted** (`tests.tsv`): collected from the test method and the methods of the same class it calls by name (transitively)
  - `components`: the `T` of `Render<T>`
  - `data`: the `data-*` written in strings. If the value in the selector is a literal, `data-row-kind=hit`. Selectors used only to find an element are also included
  - `members`: member names that appear in the arguments of `Assert.*`, and names of methods called without a receiver. General names such as those of LINQ, bUnit and strings are excluded
- **What cannot be read**: assertions inside helpers outside the class (Harness, Support, Fixtures), and checks that do not use `Assert.*` (`RuleResult` of governance, the predicates of `cdp.WaitForAsync` in the real-environment tests). A row whose 3 columns are empty is one of these. Use the list to find candidates, and judge by reading the source
- **summary.md**: the counts per layer, the class table of feature × layer, and the `data-*` read in 2 or more layers (candidates for overlap in the UI)
