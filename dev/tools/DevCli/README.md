# DevCli — the development entry point

One CLI for the development procedures (tests, starting the debugger, self-observation). It needs only the .NET SDK and is the same one line from PowerShell, cmd, bash, Linux and macOS.
The root `dev.cs` (a .NET 10 file-based app) references this project with `#:project`.

Why a .NET CLI and no shell scripts: every contributor already has the .NET SDK, so nothing else has to be installed, and each procedure is written once.

- A bash script needs Git Bash on Windows, and `bash` in PowerShell resolves to WSL. Keeping bash and PowerShell versions side by side lets them drift apart.
- PowerShell Core, NUKE or Cake add a prerequisite.
- A prebuilt exe would run stale procedures and lock its own output, so each start goes through `dotnet` and pays the 2–3 seconds noted below.

```bash
dotnet dev.cs                                     # list the commands and how to run the other dev tools
dotnet dev.cs test                                # all tests (explicit real-environment tests and benchmarks are only counted)
dotnet dev.cs test --unit                         # unit, architecture and OS-specific unit tests only (use this while working)
dotnet dev.cs test --repeat 5                     # run all tests 5 times on one build and print the totals (flakiness check). Logs: artifacts/test-logs/run-<n>/
dotnet dev.cs test --skip-build                   # skip the build (right after building)
dotnet dev.cs test --only Integration --cores 2 --load 2 --repeat 5   # like a slow CI runner: 2 CPUs and 2 spinning threads (reproducing flaky tests)
dotnet dev.cs debugger                            # stop the previous debugger -> build -> start. The default browser opens the UI
dotnet dev.cs debugger --debuggee console         # also start a debuggee once the debugger answers (console / blazor)
dotnet dev.cs debugger --cdp                      # open a throwaway-profile Chrome with CDP on 9222 (UiProbe reads the DOM)
dotnet dev.cs debugger --headless                 # --cdp without a window (1400x900). Agents use this
dotnet dev.cs debugger --no-launch                # stop and build only
dotnet dev.cs debugger --stop                     # only stop what the previous run started
dotnet dev.cs self-observe build                  # self-observation: build the stable set if missing, then build the dev RTD instrumented by it (--refresh-stable rebuilds the set)
dotnet dev.cs self-observe up                     # start observer -> dev RTD -> ConsoleSample and supervise in front (--headless / --observer-ui / --no-debuggee)
dotnet dev.cs self-observe down                   # stop what up started
dotnet dev.cs pack                                # build the instrumentation package and the debugger tool into the local feed and print how to use them
dotnet dev.cs unity sync                          # rebuild the Unity package that the Unity debuggee uses
dotnet dev.cs unity verify-signed <tgz> --version <v> --repository <url> --revision <commit>  # check a tarball signed by upm pack against what pack assembled (the release workflow)
dotnet dev.cs rehearse <folder>                   # before a release: install the packages in <folder> in a fresh Windows Sandbox as the README says
dotnet dev.cs csscheck                            # list duplicated looks in scoped CSS (--min-shared 4 lowers the threshold)
dotnet dev.cs docs moved <base>                   # after moving sections between documents, list only the lines whose text changed (--head <commit>, path filters)
dotnet dev.cs docs stale                          # list the English translations whose Japanese original changed since (exit code 1 if there is any)
dotnet dev.cs docs stamp <path>...                # after retranslating, record the version of the original in these translations
```

`dev.cs` sets `PublishAot=false` (the file-based default `true` disables reflection-based JSON serialization). Each start takes 2–3 seconds (the SDK checks whether this project changed and rebuilds it if so). `dotnet run --project dev/tools/DevCli -- <command>` behaves the same.

## Environment

- **The SDK is pinned to the 11 line** by `global.json` at the root (the newest installed 11.0.x). Install the SDKs at the patches CI uses (`dotnet-version` in `.github/workflows/ci.yml`): the lock files also pin the packages an SDK adds by itself, so the restore stops with `NU1004` at another patch
  - The product and the tests target .NET 10; one debuggee targets .NET 11 to check runtime async
  - RefactorCli's Roslyn (`RoslynVersion`) matches the Roslyn shipped with SDK 11; with only another SDK line installed the build stops
- The root solution is `RealtimeDebugger.slnx`. Where `.slnx` cannot be resolved, build a test project's csproj directly: `dotnet build tests/Unit/RealtimeDebugger.Tests.Unit.csproj`
- **Checking outside Windows** uses Ubuntu on WSL (an SDK installed with `dotnet-install.sh` in `~/.dotnet`). Copy the working tree into the Linux file system first and run the same `dotnet dev.cs test` there:
  `rsync -a --delete --delete-excluded --filter=':- .gitignore' /mnt/<drive>/<...>/RealtimeDebugger/ ~/rtd/`
  - Never run it under `/mnt/`: the entry point stops there, but `dotnet` has already built the entry point into the Windows `obj`
- In environments where sandbox approvals or escalations may not keep the working directory (Codex and the like), pass project paths as absolute paths

## test

Builds the solution once (output in `artifacts/test-logs/build.log`), then runs the test projects (= layers) in parallel with `dotnet run` (in stages on a machine with few CPUs; see "Few CPUs" below). Projects do not share ports (`TestPorts` in `tests/Harness`).
Output does not go to the screen: each project writes `artifacts/test-logs/<project>.log`, and the command prints only the counts and the names of failed tests.

```
== result
  Unit: Total: 1142, Errors: 0, Failed: 0, Skipped: 0, Not Run: 0, Time: 8.444s
  ...
  total: 1317
  slow waits: 0
  stalls: 0
  time (prev = 2026-10-03 20:16 62c7373+dirty):
    Integration: 31.3s (prev 33.0s)
    ...
  slowest tests:
    13.2s (prev 14.5s)  Integration: RealtimeDebugger.Tests.Integration....
```

- **Running tests**: "run the tests" means all tests (`dotnet dev.cs test`). While working use `--unit`. Do not cut the output with `| tail -N`; read the log files with search and read tools (when the names of failed tests scroll away, the whole run has to be repeated)
- **Test projects** are one per layer (`tests/Unit`, `Integration`, `Browser`, `RealEnvironment`, `Benchmarks`, `Architecture`) plus `tests/Platforms/<OS>` ([testing.md](../../../docs/ja/development/testing.md)). Add a new test project to `Projects` in `TestCommand.cs` too (otherwise `test` names it and stops)
- **One project or explicit tests** run directly, e.g. the real-environment tests: `dotnet run --project tests/RealEnvironment/RealtimeDebugger.Tests.RealEnvironment.csproj -- -explicit only`
- **Browser tests** (`tests/Browser`) use headless Chrome / Chromium (`RTD_BROWSER` names the executable; Edge is never picked because it signs in with the Windows account). Without a browser they are skipped, not failed. They run while the dev debugger app is open
- **Windows capture tests** open windows on the display chosen by `RTD_TEST_DISPLAY` (an index into `Screen.AllScreens`; default is the first non-primary display). The capture test is skipped in a disconnected session (Remote Desktop and the like), where nothing is composed
- **CI**: `.github/workflows/ci.yml` runs the same `dotnet dev.cs test` on GitHub Actions (Windows) for pushes to `main` and pull requests. A failed run, or a run where a test passed only on rerun, uploads `artifacts/test-logs/`; a passing run also runs `pack` and uploads the packages
- **Inventory**: after a full run, `dotnet run --project dev/tools/TestInventory` lists the tests by layer, feature and asserted target ([TestInventory](../TestInventory/README.md))
- **Slow waits**: waits that passed but were slow (`SlowWaits` in `tests/Harness`) are written per project to `slow-waits-<project>.log` and the count is always printed (even 0)
- **Stalls**: when a test process itself stalls for 1 s or more (`ProcessStallWatch` in `tests/Harness`), one line per stall goes to `stalls-<project>.log` and the count is always printed (even 0)
  - `watch thread woke late` means the whole process was paused or got no CPU; `thread pool work item ran late` alone means the thread pool was starved. Tests do not fail on it
- **Timing history**: only full runs append one line per run to `artifacts/test-history.tsv` and print it next to the previous full run. Per-test times keep only the previous run in `artifacts/test-history-tests.json`
  - Parallel runs vary by 10–20%, so this is for noticing a changed order of magnitude, not a judgement. `--unit`, `--only`, `--cores` and `--load` runs are not recorded
- **Reproducing flaky tests**: `--cores N` limits the test processes (and the debuggees and browsers they start) to the first N CPUs
  - `--load N` runs N spinning threads on the same CPUs. Both apply after the build. `--only` runs the named projects only. Such runs are not recorded in the timing history
  - The CI runner has few CPUs and is slow; tests that assume timing or ordering break there first. Reproduce here before fixing, and check that the old form fails here ([testing.md](../../../docs/ja/development/testing.md))
- **Reruns**: a full run (`test` with no `--unit`, `--only`, `--repeat` or `--load`) runs the failed tests once more after every project has finished, each project alone. If they all pass, the run is green
  - The result always prints `reruns: N` (even 0) with the names; the first failure stays in `<project>.log` (the rerun goes to `reruns/<project>.log`) and the names go to `flaky.tsv`. On GitHub Actions the names are also a warning annotation, and the logs are uploaded
  - It does not rerun when more than 5 tests failed or a project ended without naming a failed test. A rerun that passes is a flaky test, to be read and fixed or filed ([testing.md](../../../docs/ja/development/testing.md) "CI")
- **Few CPUs**: with fewer than 4 usable CPUs (the machine's count, or `--cores N` if smaller) the projects do not all run together. They run in stages: the projects that start no processes together, then Integration, then Browser. The result prints a `stages:` line
  - On 2 CPUs, running every project together delays process start-up and page loads by tens of seconds, past the wait limits. With 4 or more, all projects run together as before
- **Outside Windows**: Platforms.Windows is not run and the build gets `-p:EnableWindowsTargeting=true` (see "Environment")
- **When it stops without starting**: the `debugger` supervisor is running (the build would fail with MSB3027), another `test` is running (they fight over the output), or a test project under `tests/` is missing from `Projects` in `TestCommand.cs` (it prints the name)
- Test processes are also started under the supervisor (below), so Ctrl+C closes them all. The record is `artifacts/run-tests/processes.tsv`

### Tests of a records repository

The working records of this project (task documents, investigations, reviews, the roadmap) are not in this repository. Whoever keeps such records clones their own repository into `records/` (ignored by git).

- If `records/governance/` holds test projects (`*.csproj`), `test` builds them after the solution and runs them with the other projects, also under `--unit`. Each appears as `Records.<project name>`
- This repository knows only the place. What those tests check belongs to the records side: typically that the records' links into this repository resolve, and that nothing private to the records leaked into this repository
- Without `records/`, nothing changes

## debugger

Starts the debugger (the browser host `src/Hosts/App`) to look at the real UI. By default the default browser opens `http://localhost:5710/`.

- `--cdp` opens a throwaway-profile Chrome with CDP on 9222 so that `dev/tools/UiProbe` can read the DOM; `--headless` does the same without a window (agents use this)
- `--debuggee console|blazor|load` also starts a sample debuggee once the debugger answers (output in `artifacts/run-debugger/debuggee.log`). `load` is the sample that runs statements at a steady, high rate (a few thousand a second), for checking how the debugger behaves once the records fill their limits (`dotnet dev.cs soak` runs it for 15 minutes and fails if the UI degrades: [Soak](Soak/README.md))

The UI and the Control API require the Access Token the debugger writes at each start ([.rtd/SKILL.md](../../../.rtd/SKILL.md)「Access Token」). The browsers the entry point opens get a URL with the value; the `ready:` line, the terminal and the logs never show it.
When you open a tab or call curl by hand, read the file and never paste the value into chat or logs.

- **Never build while it runs**. The RCL DLL is locked, the copy fails (MSB3027), and you end up measuring old binaries without noticing. The entry point always stops → builds → starts, and does not start when the build fails. `test` refuses to start while it runs
- **JS failures show up in the .NET log** (`client-log.js` sends unhandled exceptions and `console.error` / `console.warn`). When the page is blank, read `Browser console` / `Browser exception` in the debugger's log file
- **The debugger's log file** is one per start, `debugger-<start time>.log` in `RealtimeDebugger/logs/` under the user's LocalApplicationData (the newest 10 are kept), however it was started
  - Its path is the `Log file:` line at startup (here it is in `artifacts/run-debugger/debugger.log`)
- **Never kill browsers or the debugger by name**: `taskkill //IM chrome.exe` also kills the browser the person uses, and `//IM RealtimeDebugger.exe` also kills the two debuggers of self-observation. Close what you started by PID (below)
  - A debugger started another way (VS F5 and the like) locks the output, and the build fails with MSB3027. When you start one by hand, keep `$!` and use `taskkill //PID <pid> //T`
- UI performance (DOM updates, tick delay, WebSocket volume, host CPU) is measured with UiProbe's `measure` ([UiProbe](../UiProbe/README.md)). Open the UI in a throwaway-profile Chrome (Edge starts syncing with the Windows account)
- Agents start it in the background, wait for the line starting with `ready:` (UI URL, CDP port), then touch the UI, and stop it with `dotnet dev.cs debugger --stop`

## self-observe

The steps for observing RTD with RTD, the ports and the layout are in [self-observation.md](../../docs/self-observation.md). This section covers only what the entry point does.

- `build`: if the stable set (`artifacts/self-observe/stable/`) is missing or `--refresh-stable` is given, build it; then build the dev RTD instrumented by it (`latest/`). Refuses to start while `up` or `debugger` runs (they fight over the output)
- `up`: start the observer (:5310; UI :5311 with `--observer-ui`) → the dev RTD (:5300, UI :5301) → ConsoleSample (not with `--no-debuggee`), each after the previous debugger answers (its Access Token works on `GET /api/runs`). When both debuggers have ended, it closes the rest and ends
  - `--headless` opens the dev RTD's UI in headless Chrome (CDP 9223). `--observer-ui` makes the observer debugger open the default browser (for a person). Otherwise no browser opens (the URLs are on the `ready:` line)
  - Before starting it prints the distance between the stable set's commit and HEAD. When the observer never answers, try `self-observe build --refresh-stable`
- `down`: send `POST /api/shutdown` with the file's value as Bearer to both debuggers (they flush settings and the session) → wait up to 20 seconds for the supervisor → close whatever the record still lists
- Output goes to `artifacts/self-observe/logs/<role>.log`; the record is `artifacts/self-observe/processes.tsv`

## pack

Builds the packages that projects outside this repository use, and puts them in the local feed `RealtimeDebugger/feed/` under the user's LocalApplicationData (independent of where this repository is). The Unity package goes next to it, in `RealtimeDebugger/unity/`:

| Package | Contents |
|---|---|
| `RealtimeDebugger.Instrumentation` | the runtime with Protocol (`lib/`), the props and targets that decide whether the referencing project is instrumented, separate its output, instrument it and check what leaves through publish and pack (`build/`, `buildMultiTargeting/`), the rewriter and its notices (`tools/net10.0/`), the rewriter compiled ahead of time for this machine (`tools/<os>-<cpu>/`) |
| `RealtimeDebugger` | the debugger as a dotnet tool (command `rtd`) with its notices |
| `com.prota-p.realtimedebugger-<version>.tgz` | the Unity package (UPM) laid out as in「unity sync」, with the notices of what it bundles. Like an npm tarball, the top folder is `package/` |

- The version is `<released version>.dev.<UTC yyyyMMddHHmm>` (the released version is `RtdReleaseVersion` in `src/Packaging.props`, with the package information common to the packages). It sorts after that release and never takes a released name; only the release workflow packs the bare version
- The version changes every run: a rebuilt package with the same version would be hidden by the users' NuGet cache. A second run within the same minute stops. The feed and the Unity folder keep the 5 versions of each package written last (by file time, not by name; the one just built always stays)
- The instrumentation package comes with its symbol package (`.snupkg`, with the PDBs of the runtime and Protocol). The tool has its PDBs inside. The notices (`THIRD-PARTY-NOTICES.txt`) are written by NoticeForge from the publish output of what each package bundles (`noticeforge.json`). The runtime's dependencies are package dependencies and are not bundled
- After writing the Unity tarball it reads it back and stops if Unity could not install it as is
  - It checks: every entry under `package/`, the name and version in `package.json`, a `.meta` for each asset (and no stray one), no GUID used twice, the runtime DLL, the rewriter and the ILPostProcessor asmdef
  - Installing it into a fresh Unity project is the real-environment test `UnityPackageTests` ([dev/unity/README.md](../../unity/README.md))
- The rewriter is published twice: as IL that `dotnet` runs, and compiled ahead of time (Native AOT) for the OS and CPU of this machine when that is Windows x64 or Linux x64. The second takes about half a minute and needs the platform's C toolchain (on Windows the C++ build tools of Visual Studio, on Linux `clang` and `zlib1g-dev`); it cannot build for another OS, so `pack native <dir>` compiles only that and `pack --native <dir>` bundles what other machines compiled. The Unity package gets both as well ([code-transformation.md](../../../docs/ja/internals/code-transformation.md)「書き換えツールの 2 つの形」)
- Work files are in `artifacts/pack/` (recreated every run). It builds in Release, so it does not fight a running dev debugger (Debug)
- At the end it prints the `nuget.config`, the `PackageReference`, `dotnet restore --force-evaluate` (a plain restore keeps the version a floating `<major.minor.patch>-*` reference already resolved) and the `dotnet tool` line to use in the other project. Both take `RealtimeDebugger*` only from the local feed
  - It also prints the three steps of use: add the package, run `rtd` at the repository root (it creates `.rtd/` and turns instrumentation on), build and run as usual
  - The name is not taken on nuget.org yet; with `--add-source` or a plain extra source, a squatter's higher version there would win
  - The `nuget.config` maps `RealtimeDebugger*` to the local feed with `packageSourceMapping`; the tool line uses `tool-nuget.config` next to the feed, which lists only the feed
  - On Windows the `nuget.config` names the feed as `%LOCALAPPDATA%\RealtimeDebugger\feed` (NuGet expands it), so the file committed in the other repository carries no user name
- The package READMEs (`PACKAGE.md` next to each csproj) say what the user needs (.NET 10 SDK, `.rtd/` at the repository root)
- The projects in this repository keep their project references (`Debuggees.targets` passes the rewriter built here and requests instrumentation; it reads only the targets and sets `RtdbSeparateOutput=false`, so debuggees keep their output folder)

### pack --release

For the release workflow (`.github/workflows/release.yml`; its header says when it runs and what it publishes). Packs the bare released version and leaves everything in `artifacts/pack/`: the packages in `packages/`, the assembled Unity package in `artifacts/pack/unity/com.prota-p.realtimedebugger/`, which the workflow then signs with Unity's `upm pack` and checks with `unity verify-signed`. It does not touch the local feed and prints no usage. It fails unless both packages hold every ahead-of-time rewriter. How a release is made: [AGENTS.md](../../../AGENTS.md)「Build and test」.

## unity sync

Assembles the Unity package `com.prota-p.realtimedebugger` (UPM) in `artifacts/unity/com.prota-p.realtimedebugger/`. The Unity debuggee installs this folder with a `file:` line in `Packages/manifest.json`, so the real-environment tests go through the same layout as the tarball users install.

| Path in the package | Contents |
|---|---|
| `package.json`, `README.md` | from `src/UnityPackage/` (`package.json` gets the version `<released version>.dev.local`; `PACKAGE.md` becomes the README for Unity users) |
| `Runtime/` | the instrumentation runtime's dependency closure (the publish of `dev/unity/RtdUnityPlugins`) |
| `Runtime/Transformer~/` | the rewriter. Unity does not import folders ending with `~`; the ILPostProcessor looks for it next to the runtime DLL. `unity sync --native` adds the rewriter compiled ahead of time for this machine (`Transformer~/<os>-<cpu>/`), as `pack` always does; the plain form skips the half minute that takes |
| `Editor/CodeGen/` | the ILPostProcessor sources (`src/UnityCodeGen`), compiled by Unity |

- Every file and folder Unity imports gets a `.meta`: a tarball package is extracted where Unity cannot write, and an asset without a `.meta` is ignored there. The GUID is derived from the path in the package, so it stays the same across versions
- The folder is deleted and recreated every time. Do not run it with the Unity Editor open (the DLLs are locked). When to use it: [dev/unity/README.md](../../unity/README.md)

### unity verify-signed

`dotnet dev.cs unity verify-signed <tgz> --version <v> --repository <url> --revision <commit>` checks a tarball signed by Unity's `upm pack` against the folder that `pack` assembled (`artifacts/pack/unity/com.prota-p.realtimedebugger/`).

- Signing may add only the signature `.attestation.p7m` and `repository` in `package.json` (the git origin and commit of the folder). Any other added, missing or changed file stops it, and so does an entry that is not a plain file (a link)
- The signed `package.json` must name the given version, repository and commit (`upm pack` writes the origin and commit of the folder it signs)
- It does not check the signature itself: only Unity does, when the package is installed

## The supervisor in front

`debugger` does not exit after starting things; it keeps running in front.

- Output of what it started (debugger, debuggee, browser) goes to `artifacts/run-debugger/<role>.log`; the screen shows only the key lines
- It waits for the debugger to write the Access Token file and for the Control API to answer with it, then starts the debuggee, then waits for the UI port to answer. The browser it opens gets the value as `?token=`
- When ready it prints one line starting with `ready:` (`ready: ui=http://localhost:5710/ cdp=9222 app=<debuggee URL>`; `cdp` and `app` only when they apply). `ui=` has no token. To open another tab by hand, see [.rtd/SKILL.md](../../../.rtd/SKILL.md)「Access Token」
- Ctrl+C (including closing the window and SIGTERM) closes everything it started, whole trees, and ends. When the debugger ends by itself (`POST /api/shutdown` and the like) it also closes the rest and ends

It records the PID and start time of itself and of what it started in `artifacts/run-debugger/processes.tsv`. The next start and `--stop` close only what is listed there (including children left behind when the supervisor was killed). Only processes whose start time also matches are closed, so a reused PID never closes someone else's process. Nothing is closed by name.

## Options taken by dotnet run

Among the arguments after `dotnet dev.cs`, `dotnet run`'s own options (`--help`, `--no-build`, `-v`, `-c` and so on) are taken by `dotnet run` even after the command. The commands' options therefore use other names (skipping the build is `test --skip-build`). Help is `dotnet dev.cs` or `dotnet dev.cs help`.

## Stop the supervisor before changing the entry point

The built entry point lives in one place in the SDK cache (`%TEMP%/dotnet/runfile/dev-<hash>/`). If this project (or Harness) changes while a supervisor (`debugger`, `self-observe up`) runs, the next `dotnet dev.cs` fails with MSB3027 (including the `--stop` / `down` you need to stop it).
Stop the supervisor before changing the entry point and before a `git pull` that changes it. If you forgot, press Ctrl+C in the supervisor's window, or use the previous build: `dotnet dev.cs debugger --stop --no-build`.

## Layout

| Place | Contents |
|---|---|
| `Entry` | command dispatch, help, stopping under `/mnt/` on WSL |
| `Supervision/` | the supervisor (`Supervisor`), PID records (`ProcessRecords`) |
| `Test/` | the `test` command, timing history (`TestHistory`) |
| `Debugger/` | the `debugger` command |
| `SelfObserve/` | the `self-observe` command, locations (`SelfObservePaths`) |
| `Pack/` | `pack` |
| `Unity/` | `unity sync`, the Unity package's layout and tarball (`UnityPackage`, also used by `pack`) |
| `Rehearse/` | `rehearse`, the script of the steps that run inside the Sandbox, and [its README](Rehearse/README.md) |
| `Docs/` | `docs moved` (line counting is `MovedLines`), `docs stale` and `docs stamp` (the mark and the pairs of documents are in `Translations.cs`, also used by the governance test) |
| `Dotnet`, `Git`, `HttpWait`, `Folders` | starting the dotnet CLI and built apps, git, waiting for a server to answer, deleting output folders |

The part that pumps a started process's output into a file (`LoggedProcess`) and the dotnet started as a child (`DotnetHost`) are shared with the real-environment tests that call the entry point, so they live in `tests/Harness`.

Finding the browser, its start arguments and its throwaway profile are shared with the tests (`BrowserLaunch` and `BrowserProfile` in `tests/Harness`; `RTD_BROWSER` → Chrome / Chromium; Edge is never picked automatically).

The reader of the Access Token file (`AccessTokenFile`; location `RTD_TOKEN_DIR` → `RealtimeDebugger/` under the user's LocalApplicationData) is also shared with the tests (`tests/Harness`). The product is not referenced; only the documented file format is read.

## csscheck

Lists whether the same look keeps appearing in scoped CSS, for [coding-standards-ui.md](../../../docs/ja/development/coding-standards-ui.md)「スタイル」 ("when the same look appears a second time, extract it as a shared component").
The architecture test (`Arch.Ui.SharedLooksAreJudged`) runs the same grouping every time and fails on groups missing from its allowed list. This command is for looking into a group that failed or for browsing with a lower threshold; it never fails.

```bash
dotnet dev.cs csscheck                  # 5 or more shared declarations (default)
dotnet dev.cs csscheck --min-shared 4   # lower the threshold to see shared skeletons too
```

The target is `src/UI/Components/**/*.razor.css`. `wwwroot/css` is not checked (tokens and the base).

- Splits into `selector { declarations; ... }` blocks (a grouped selector is one block; `@` rules are ignored with their contents) and normalizes declarations to `property: value` (lower case outside quotes, normalized spaces and commas). The CSS parsing is a small in-house one with no dependencies
- **Blocks sharing at least `--min-shared` declarations are merged into one group**. Exact matches would miss them (small buttons with the same look differ in one color), so the size of the shared set decides. Groups with more shared declarations merge first
- For each group it prints "declarations shared by all", "file and selector" and "declarations only this block has" (after `+`). Groups are ordered by shared declarations, then by number of files

Not reported:

- **Duplicates within one file** (the decision to extract a component matters when another component has the same look)
- Blocks with fewer than `--min-shared` declarations (a badge with 3 declarations only shows up with a lower threshold)
- No allowed list here (the list belongs to the architecture test). **The exit code is always 0**

How to judge (when the architecture test fails):

- A **leaf** (contents are one label and the look is the whole component: button, badge, input, chip) becomes a shared component
- A **container** (a pane frame, a list row, a one-line bar: contents differ every time and only 5–7 skeleton declarations are shared) **may stay duplicated**. A thin component would need `::deep` to style its contents. What can be done is moving numbers into tokens

So "a group appeared" does not mean "fix it". What matters is that the leaf-or-container judgement is recorded (the diff of the architecture test's list).

## docs moved

After copying sections of a document into other documents (splitting a large document, gathering into another), lists only the lines whose text changed. It lets the review of a copy commit read only what changed instead of the whole move.

```bash
dotnet dev.cs docs moved <base>                        # base commit vs the working tree (including untracked new documents)
dotnet dev.cs docs moved <base> --head <commit>        # two commits
dotnet dev.cs docs moved <base> docs/ja AGENTS.md      # filter by paths (folders or files)
```

- Only `.md`. Blank lines are dropped; leading and trailing spaces, runs of spaces, link targets (inside `](…)`) and heading levels (the number of `#`) are normalized before comparing. Link texts and heading texts are compared
- Over the whole set of documents, the **count** of each normalized line is compared before and after. Lines that only moved keep their count and are not shown. Lines whose count dropped (removed or rewritten) and rose (added or rewritten) are printed with document and line number
- When the same line appears in many places (table separators and the like), the line in the document whose count changed is printed
- A renamed document is paired with its old self (present on only one side, same file name, at least half of the lines in common; git's rename detection is not used)
- **The exit code is always 0**. Whether a printed line is a fix made while copying (a new document's title, a section's preface) or a rewrite is for the reader to judge

## docs stale / docs stamp

The first line of an English translation records the Japanese original and the git blob hash the original had when it was translated:

```
<!-- translation-of: docs/ja/guide/setup.md @ 0123456789abcdef0123456789abcdef01234567 -->
```

The original is decided by the path: `docs/en/<path>` is the translation of `docs/ja/<path>`, and `README.md` of `README.ja.md`. `docs/en/README.md` is the list of documents, not a translation.

```bash
dotnet dev.cs docs stale                                  # check every translation
dotnet dev.cs docs stamp docs/en/guide/setup.md README.md # record the current originals in these translations
```

- `docs stale` compares the recorded hash with the original in the working tree (tracked or new translations; line endings do not matter, because git computes the hash as a commit would)
  - It prints one line per translation whose original changed, whose mark is missing or names another document, or whose original does not exist, and then the count. **The exit code is 1 if there is any**, 0 otherwise, so a release procedure can stop on it
- `docs stamp` replaces the mark, or inserts it with an empty line after it. The BOM and the line endings stay. If one of the paths is not a translation or has no original, it writes nothing and the exit code is 2
  - Stamp only after the translation says what the original says: the command does not compare the texts
- `git show <recorded hash>` prints the version the translation was made from, if that version was committed
- `Arch.Docs.TranslationsListed` checks the form of the mark in every test run, but not whether it is current: editing a Japanese document must not turn the tests red

## Security notes

Notes on the safeguards of the development tools (this entry point and the governance tests). They are not distributed, so they are outside the product's threat model ([threat-model.md](../../../docs/ja/security/threat-model.md) covers the debugger and the instrumentation), and they are not reviewed systematically.

- **git**: every git that this entry point and the governance tests start carries the standard argument `-c core.fsmonitor=false`, so that a command written in the repository's `.git/config` does not run on `git status`. No git that outputs diffs is called
  - Code that starts git is confined to an allowlist of files (`Arch.Security.GitCallsUseStandardArguments`; it looks at every .cs file git knows in the repository)
  - Whether git really does not run the command with that argument is checked by a periodic check outside this repository
  - Not covered: `git status` can still run a `filter.<name>.clean` command written in `.git/config`
- **`debugger --cdp` / `--headless`**: opens a throwaway-profile Chrome with a CDP port. The profile has no extensions and no everyday logins, and the port listens on loopback
