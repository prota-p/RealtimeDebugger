# tests/Architecture — Governance

The gate that mechanically protects the rules on the shape of the code (direction of dependencies, forbidden forms in concurrency, structural rules of the UI, rules for test code, and so on).
The authority for the rules themselves is [module-structure.md](../../docs/ja/development/module-structure.md), [layer-policies.md](../../docs/ja/development/layer-policies.md), [coding-standards.md](../../docs/ja/development/coding-standards.md) and [testing.md](../../docs/ja/development/testing.md).
This file covers only how to add and write governance.

## Two systems

Rules are divided into two systems by what they read.

| | Rules that read source | Rules that look at artifacts |
|---|---|---|
| What they read | The source to compile (with types resolved) | Built dlls, css, folders, documents |
| Examples | Direct calls to the clock, async void, purity of Conversion, role tags, test names, layer marks and namespaces | Direction of layer dependencies, public surface, UI injection, color tokens, no code-behind, links and heading references in documents, form of the backlog, number of files in a test folder |
| Where they run | Roslyn Analyzer. Runs on the real Compilation at every build, and shows in the IDE too | Governance tests (`dotnet dev.cs test`) |
| How a violation appears | Build error (`RTD1xxx`) | Test failure (`Arch.{Area}.{Rule}`) |

Rules that read source are Analyzers because they can use the types the compiler has already resolved.
They handle source generators, Razor output and TFM differences correctly, and nothing is compiled again inside a test.
Rules that look at artifacts cannot be judged from a single source file, so they are tests.

## Four projects, and what each system holds

| | Rules that read source | Rules that look at artifacts |
|---|---|---|
| Mechanism (detection) | Each Analyzer in `Analyzers/` | `Governance/` (NetArchTest, reflection, CSS parsing. Reading and classifying documents is in `Governance/Docs/`) |
| Policy (ID, requirement, fix guidance) | `Analyzers/GovernanceRules.cs` (diagnostic descriptors) | `Policies/ArchitecturePolicies.cs` |
| Scope (what it applies to) | Directory.Build.props of `src/` and `tests/` (which projects), and what the Analyzer decides from the Compilation (assembly name, place of the source) | Each test names a dll by a type. Modules are in `Policies/ModuleRoots`. Documents go by class; the place of records is in `Docs/DocumentPolicy` |
| Verification and self-tests | `RuleSelfTests/Analyzers/` (runs the Analyzer on source snippets) | `<module>/`, `UI/`, `Security/`, `Docs/`, `TestCode/` and `RuleSelfTests/` |

- The classes of documents are records, work in progress, and current rules
- **Why the two are asymmetric**: an Analyzer is also loaded inside VS, so it is self-contained on netstandard2.0 (it does not reference Governance or Policies).
  Its mechanism and policy are therefore in one project, and the build settings hold the scope.
  The side that looks at artifacts keeps three layers: mechanism (Governance), policy (Policies) and verification (the test folders directly under this folder)
- `RuleSelfTests/` checks that **IDs do not overlap between the two systems**, and that **the Analyzers apply to every module and test project** (they do not apply to hosts and debuggees)
- The Analyzers project cannot load itself, so `GovernanceAttachmentTests` runs the namespace rule (`Arch.Tests.NamespaceMatchesFolder`) on its source
- Policies is shared by the governance tests here and the OS-dependent test project (`tests/Platforms/Windows/Architecture/`. Its TFM differs, so it cannot live in the same project)
- The source of an OS-dependent module (`src/WindowsScreenCapture`) is checked by the Analyzers in the build of that module. The direction of its dependencies is checked by the OS test project

## Scope of the Analyzers

- **module**: an assembly whose name starts with `RealtimeDebugger.` and is not a test (hosts are left out in props)
- **Test code**: an assembly whose name starts with `RealtimeDebugger.Tests.`. The layer is decided by the source path (`tests/<layer>/`, or `tests/Platforms/<OS>/<layer>/` for OS-dependent tests)
- **Rules decided by place**: decided by a fragment of the source path (`/Application/Conversion/`, `/UI/Projections/`, `/Domain/`)
- Generated code is not checked. The exception is the C# that Razor makes from a `.razor` file (the content of `@code` and expressions. `<name>_razor.g.cs`).
  We wrote that code, so the module rules (`async void`, the clock, lock types, protobuf) check it (`GovernanceScope.IsWrittenByUs`. The diagnostic appears on the line of the `.razor` file)
- Comments in `.razor`, `.css` and `.js` are checked as text by the governance tests
- `src/UnityCodeGen` (it has no csproj, and only Unity compiles it) is out of scope

## Adding a rule

**A rule that reads source**:

1. Add a descriptor to `Analyzers/GovernanceRules.cs`. The severity is error
   - The diagnostic ID is `RTD1xxx`. The hundreds digit is the area: Concurrency 11xx, Conversion 12xx, Protocol 13xx, Ui 14xx, Domain 15xx, Tests 16xx, Comments 17xx. `RTD0xxx` is for development tools
   - Put the permanent ID `Arch.{Area}.{Rule}` in customTags, and write it on the line of the document that states the rule (`Arch.Docs.RulesDocumented`)
2. Add an Analyzer to `Analyzers/<area>/`. Decide its scope with `GovernanceScope` (assembly name, place) and `TestCode/TestLayout` (test layer)
3. Put self-tests with allowed and forbidden examples in `RuleSelfTests/Analyzers/` (`Support/AnalyzerRunner`). Also put a violation in real code once, and confirm that the build stops with the expected ID
4. Write an exception at the place of the violation, as `#pragma warning disable RTDxxxx` with a comment that gives the reason.
   Derive exclusions by TFM or module from the Compilation (for example, the lock type rule is not applied to a Compilation without `System.Threading.Lock`)

**A rule that looks at artifacts**:

1. If the existing rules cannot detect it, add one to `Governance/Rules/`, in the folder of its area (`Docs/`, `Code/` for code and comments, `UI/`)
2. Add a `RuleIdentity` (permanent ID, requirement, fix guidance) to `Policies/ArchitecturePolicies.cs`. Do not put the inspection method in the ID.
   Write the ID on the line of the document that states the rule (`Arch.Docs.RulesDocumented`)
3. Call the rule in `<module>/` (for a cross-cutting rule, the name of the concern, such as `Docs/`, `Security/` or `TestCode/`)
4. For a new detection mechanism, put self-tests with allowed and forbidden examples in `RuleSelfTests/`, and confirm that a deliberate violation turns red for the expected reason

## How to write

- Write a dependency rule in the **forbidding form (must not depend on)**. Avoid the allowing form unless the role of the target is clearly defined.
  Do not make excessive positive rules such as "forbid all dependencies between application services"
- Do not write a namespace as a string. Derive it from code with `typeof(...).Namespace`, so that it follows renames and moves automatically (`Arch.Tests.NoNamespaceLiteral` checks this in the governance tests)
- The implicit build of F5 and Test Explorer in VS skips Analyzers (the SDK default). Violations are stopped by `dotnet dev.cs test` and by an explicit build
- Do not mix a stronger inspection mechanism and a change of policy (the rule itself) in one diff (when it turns red, you cannot tell which one caused it)
- When a mechanism finds its targets by scanning, pair it with a test that fixes the list of targets (so that it does not pass with missed targets or with none)
- The governance test projects reference all of src and are part of the build (do not make a project that can break unnoticed)
- Decide whether to bring in a heavy analysis foundation by the structure of its cost (an entrance fee paid once, or proportional to the count)
