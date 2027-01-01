# RealtimeDebugger project notes (for Claude Code)

For the work guide shared by all agents (running tests, RefactorCli, the chain of authority of the documents, language conventions), AGENTS.md is the single source of truth. It is imported below.

@AGENTS.md

The entry to the procedures only for this PC and to the practices of whoever keeps the work records (outside git. In an environment without it, it is simply not read):

@AGENTS.local.md

## Notes specific to Claude Code

- The permission settings of the repository are in [.claude/settings.json](.claude/settings.json). Put there **only what is specific to this repository** (the deny of `dotnet test`). General tool permissions, the shell, which tool to use when, and `MSBUILDDISABLENODEREUSE` belong to the user's global settings
- `dotnet test` is blocked. Use the test commands in AGENTS.md
- **How to run tests (while working)**: while working `dotnet dev.cs test --unit` (unit and governance. Ten-odd seconds), all tests (`dotnet dev.cs test`. About 40 seconds + the build) once at the end, reruns of a single integration test up to 3 times, and measurements (Release benchmarks) once
  - Unit tests and integration tests (except real-environment tests) run even with the debugger app under development left open (the integration tests do not use the product's default port). However, one started with `dotnet dev.cs debugger` has the same build output folder, so stop it before running them
