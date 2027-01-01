# RefactorCli

A Roslyn-based refactoring CLI that supports development. Unlike text replacement such as sed, it makes semantic transformations (including references, overrides and documentation comments).

Its position: it runs with only the permission `Bash(dotnet:*)`, so AI agents can refactor safely without permission prompts.

## Common options

The tool performs destructive operations, so every command has the following options in common.

| Option | Meaning |
|---|---|
| `--solution <path>` | The target solution / project (`.slnx` / `.sln` / `.csproj`). Required |
| `--dry-run` | Do not apply the changes; only report what would change |
| `--show-diff` | Show the changes as a diff. Recommended together with `--dry-run` |
| `--verify` | Compare the compile errors before and after applying, and **abort applying** if there are new errors (exit 4). **ON by default** |
| `--no-verify` | Skip the verification above (faster, but missed reference updates cannot be detected) |
| `--allow-baseline-errors` | Go ahead knowing that there are compile errors from before applying (by default it aborts) |

`--show-diff` lists the changed lines with `-` / `+`. It adds no context lines before and after (the purpose is to be able to judge the content before applying; reproducing a complete unified diff is not a purpose). **When several changes fall on the same line, they are put in 1 hunk, and the `+` side is taken from the actual text of the changed document** (drawing each change by applying it separately to the text before the change would leave no `+` line in its final form).

```
  src\Protocol\Messages\Encoding\StatementFlagBuffer.cs (1 change(s))
    @@ line 108 @@
    -         public int[] ToArray()
    +         public int[] ToWordArray()
```

`--verify` is slow because it compiles all projects twice, but **it is ON by default because Roslyn's reference updates miss some** (there was a case where `move` silently dropped 6 of about 60 files). The key of the comparison is (project name, diagnostic ID, message) and does not include the position, so lines shifted by a rename are not falsely detected as new errors.

**In a healthy state there are 0 existing errors**, and if there are not 0, it stops without applying (either the source is broken or the semantic analysis of the workspace has degraded. Fix either one first. Use `--allow-baseline-errors` only to go ahead knowingly).

Generated documents (such as the component types made from `.razor`) are also in the compilation, so **verify stops the rename of a C# type that is referenced only from `.razor`** (Roslyn does not rewrite the `.razor` itself, so fix the markup by hand). However, references that do not appear in the compilation (CSS class names, strings) are outside what verify covers, so searching for remaining references is still needed.

The health of the semantic analysis depends on the package versions matching. `RoslynVersion` (csproj) must be **the same version as the Roslyn shipped with the SDK**. If it is older, the Razor source generator is not loaded because of `ReferencesNewerCompiler`, and it goes back **silently** to a state where not one component type generated from `.razor` can be resolved. If the SDK is replaced and the versions differ, the warning `RTD0001` appears at build time.

```
Verify: comparing the compilation errors before and after the change...
Verify: this change introduces 3 new compilation error(s). Nothing applied.
  RealtimeDebugger.Protocol: CS0101 The namespace '...' already contains a definition for 'ProjectInstrumentationMap'
```

Mistakes in command-specific options are detected before the solution is loaded (which takes tens of seconds).

## Commands

### `rename` — semantic rename of a symbol

```bash
# dry-run (check the changes as a diff)
dotnet run --project dev/tools/RefactorCli -- rename \
  --solution RealtimeDebugger.slnx \
  --symbol RealtimeDebugger.Protocol.Messages.Encoding.StatementFlagBuffer \
  --new-name StatementBitBuffer \
  --dry-run --show-diff

# Apply (remove --dry-run). A member is named by "metadata name of the type.member name"
dotnet run --project dev/tools/RefactorCli -- rename \
  --solution RealtimeDebugger.slnx \
  --symbol RealtimeDebugger.Protocol.Messages.Encoding.StatementFlagBuffer.ToArray \
  --new-name ToWordArray
```

- `--symbol` is the CLR metadata name (generics are `` `1 ``, nested types are separated by `+`)
- Overloads with the same name are renamed together by `RenameOverloads`
- Specific options: `--include-strings` (also replace inside string literals) / `--exclude-comments` (do not replace inside comments) / `--rename-file` (the file name follows too). `--rename-file` **works only for renames of types**. Making a file name follow a member name makes no sense, so it is judged by the kind of symbol and dropped

### `rename-batch` — several renames with 1 solution load

```bash
dotnet run --project dev/tools/RefactorCli -- rename-batch \
  --solution RealtimeDebugger.slnx --pairs renames.txt --dry-run --show-diff
```

`--pairs` is 1 pair per line (separated by whitespace). Empty lines and lines starting with `#` are ignored.

```
# In the order type → its member (write the later line with the new type name)
RealtimeDebugger.Protocol.Messages.Encoding.StatementFlagBuffer  StatementBitBuffer
RealtimeDebugger.Protocol.Messages.Encoding.StatementBitBuffer.ToArray  ToWordArray
```

- **The order in the file is the order of applying**. The Solution is updated each time one is applied, so later symbols are resolved from the updated Solution. To name a member after renaming its type, as in the example above, **write it with the new type name**
- **If even 1 cannot be resolved, nothing is applied** (exit 2). Applying happens once at the end, so no file has been changed at this point. All that could not be resolved are reported together, so one run brings out all the mistakes
- The specific options are the same as for `rename` (`--include-strings` / `--exclude-comments` / `--rename-file`)

### `change-namespace` — bulk operation on usings per namespace

```bash
# When only some types moved to another namespace: add a using
dotnet run --project dev/tools/RefactorCli -- change-namespace \
  --solution RealtimeDebugger.slnx \
  --from RealtimeDebugger.Protocol.Domain.Models \
  --to RealtimeDebugger.Protocol.Messages \
  --mode add --dry-run --show-diff

# When the whole namespace moved: replace the using
dotnet run --project dev/tools/RefactorCli -- change-namespace \
  --solution RealtimeDebugger.slnx --from <old> --to <new> --mode replace
```

- `--mode` is `add` (default) / `replace`
- **The judgement is made at the syntax level (whether `using X;` is present). It does not depend on semantic analysis, so it works even while the destination namespace does not exist yet and the compile is broken** (for uses such as recovering the referencing side right after changing the `package` of a proto)
- The price is that `--to` is also added to files that have a using of `--from` but do not use the moved types. It assumes that surplus usings are collected with `dotnet format analyzers --diagnostics IDE0005`
- When deciding where to insert, `--mode add` keeps the order if the sibling usings are in dictionary order
- Files under `bin` / `obj` (generated code such as protobuf) are not targets

### `move` — file move + namespace sync

```bash
dotnet run --project dev/tools/RefactorCli -- move \
  --solution RealtimeDebugger.slnx \
  --file src/Protocol/Messages/IProtocolMessage.cs \
  --to-folder Messages \
  --dry-run --show-diff
```

- `--to-folder` is the folder relative to the project directory
- The namespace is derived from the project's default namespace + the folder structure
- Unlike `change-namespace`, it **involves semantic analysis**, so on the referencing side only "the files that actually use the type" are updated (usings are also removed and added properly). It works correctly only while the compile passes
- **MSBuildWorkspace cannot apply changes to the properties of a document (folder, path)** (`NotSupportedException`). So this command works in 2 stages
  1. Apply the namespace rewrite and the reference updates to the workspace as "text changes"
  2. Do the physical file move separately with `File.Move` (`Moved:` appears after `Applied:`)
- It assumes an SDK-style csproj (implicit glob). For a project with explicit `Compile` items, the csproj needs separate care

## Operating rules

It is a destructive tool, and practice has shown that **Roslyn's reference updates miss some silently**, so follow these.

- **Applying `move` / `rename` in succession is forbidden**. Put a build between each, or leave it to `--verify` (ON by default). If you apply the next with a miss still left, the later one judges the using of the now unresolved type "unneeded", and the miss **grows into a deletion**
- After a move or a rename, do not regard it as complete until you have confirmed with `rg` that "zero references to the old namespace / old name remain". **Include `.razor` in the search** (Roslyn's rename does not update Razor). `change-namespace` targets only `using X;` lines, so **alias usings (`using A = X.Y;`) and fully qualified references remain**
- **Make file names follow with `git mv`**. `--rename-file` works only in a dry-run, and becomes `NotSupportedException` when applying (Roslyn does not support changing document properties)
- **When renaming to a short common word, add `--exclude-comments`**. Replacement inside comments is ON by default, so renaming to a word like `Name` also rewrites unrelated comments (always check with `--dry-run --show-diff`)

## Constraints and cautions

- Only symbols that have a source definition (symbols with only a metadata reference cannot be renamed)
- `[warn] Found project reference without a matching metadata reference: ...` while loading is **benign**. It comes from matching build-only references that include `ReferenceOutputAssembly=False`, and the semantic analysis has not degraded (confirmed by the breakdown of `--verify`'s existing errors being only 2 Razor-generated types). The warn / error that the Razor-generated types of the Blazor debuggee cannot be resolved is also a known event
- Checking the build and the tests after applying is the responsibility of the caller
- **This tool has no automated tests**. The safeguards are the check before applying with `--dry-run --show-diff` and recovery with git

## Structure

| File | Role |
|---|---|
| `Program.cs` | Entry point. Command dispatch and usage |
| `CommonOptions.cs` | Cuts out the common options (the rest is passed on as command-specific options) |
| `RefactorSession.cs` | Creates the MSBuildWorkspace, opens the solution, reports and applies the changes, runs the file moves |
| `Commands/IRefactorCommand.cs` | The contract of a subcommand. Builds a new `Solution` from an input `Solution`. `PendingFileMove` is also here |
| `Commands/RenameCommand.cs` | Implementation of `rename` |
| `Commands/RenameBatchCommand.cs` | Implementation of `rename-batch` |
| `Commands/SymbolRenameSupport.cs` | Symbol resolution and rename settings shared by `rename` / `rename-batch` |
| `Commands/ChangeNamespaceCommand.cs` | Implementation of `change-namespace` (syntax level) |
| `Commands/MoveCommand.cs` | Implementation of `move` (semantic analysis + file move) |

The namespace sync of `move` needs `IChangeNamespaceService`, which is a service of the Features layer and is not in the default MEF composition of MSBuildWorkspace. So `Microsoft.CodeAnalysis.CSharp.Features` is referenced and composed explicitly in `RefactorSession.CreateHostServices`.

To add a command, add an implementation of `IRefactorCommand` to `Commands/` and register it in `Program.Commands`. Option parsing (`TryParseOptions`) and execution (`ExecuteAsync`) are separate so that mistakes in the arguments are rejected before the solution is loaded.

## Direction of growth (when needed)

- Generalize it into an independent repository / OSS

