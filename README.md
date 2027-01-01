<!-- translation-of: README.ja.md @ 5ee26b1cac7776720c528a935b6f120fc5f1cd70 -->

# RealtimeDebugger

English | [日本語](README.ja.md)

RealtimeDebugger is a debugger that lets you examine a running C# program (the **debuggee**) **without suspending it**. The screen shows which code is running right now. Place a **Tracepoint** on a line you care about, and you can watch the values of its variables change.

It is made for programs whose state keeps changing with input and time, such as games, GUIs, and networked apps. If you stop such a program at a breakpoint, a timing-dependent bug may not reproduce. Each stop also interrupts what you were doing, so you cannot test your hypotheses at a good pace. With RealtimeDebugger, people and AI agents look at the same record of an execution to understand the code.

> This is an **alpha** release. The behavior and the output format can change between versions.

![A Unity game keeps running while its code is highlighted, and a Tracepoint shows values](docs/images/readme/overview.gif)

A Unity game being examined while it keeps running. The lines that run are highlighted, and a Tracepoint placed on a line shows the values at that moment.

## Features

Logs and breakpoints show only the places you guessed and prepared in advance. RealtimeDebugger first shows you where the program ran, and from there you can go straight to the values.

- **See what runs without preparing anything**: For every statement, you can always see whether it ran recently.
- **Place Tracepoints while the program runs**: The debuggee records the values of variables each time it runs a statement that has a Tracepoint. You do not need to change the code, rebuild, or restart.
- **Slow down or hold individual statements**: You can make a statement wait briefly each time it is reached (slow motion), or hold it until you release it. Only the thread that reached the statement is held.
- **Go back in time**: The debugger always keeps the last few minutes: when every statement ran, and the values recorded at Tracepoints. When you wonder "what was that?", save the record and open it later.
- **Let AI read the same record**: Through an HTTP API and text files, an AI agent can read the same record as you and place Tracepoints. It can base its explanation on what actually happened instead of on a guess ([.rtd/SKILL.md](.rtd/SKILL.md)).

## Use cases

RealtimeDebugger is a debugger, but it is not only for hunting bugs. Because you see the program as it runs, it also helps you understand code.

- **Understand code written by people**: When you take over code, or work with code a teammate wrote, you can run it and confirm "this is the part that is running now".
- **Understand code written by AI**: People increasingly have to check code that AI agents wrote. When you did not write the code yourself, reading it is rarely enough to feel that you understand it. Seeing how it actually ran backs up your understanding with facts.
- **Discuss the same facts**: People and AI agents can talk while looking at the same record of an execution.

## Requirements

The machine where you build needs the **.NET 10 SDK or later**, including when you use RealtimeDebugger with Unity. The debugger's screen opens in a browser (Chrome or Edge).

| Debuggee | Support |
|---|---|
| .NET | All features are available. Running the debuggee is tested on .NET 10 and .NET 11. Building is tested on Windows and Linux. |
| Unity 6 or later | You can observe Play Mode in the Editor. Player builds (Mono and IL2CPP) are covered only when you enable them explicitly. |
| .NET Framework 4.7.2 or later, Blazor WebAssembly | Only some features are available (experimental support) |

On a PC where Windows Smart App Control is set to On, RealtimeDebugger may not run. Smart App Control blocks unsigned programs, and a .NET app you build yourself is blocked in the same way. If that happens, turn Smart App Control off.

For what RealtimeDebugger cannot do and the detailed conditions, see [Environments and constraints](docs/en/guide/environments.md).

RealtimeDebugger is for examining programs under development. **Do not use it in a production environment or with a program that handles production data.**

## Getting started

You can get started in three steps.

1. Start the debugger
2. Run your app with instrumentation (command line, Visual Studio, or Unity)
3. Observe

### Step 1: Start the debugger

Install the debugger, and start it at the root of the debuggee's repository.

```
dotnet tool install -g RealtimeDebugger --prerelease
rtd
```

The debugger's screen opens in your browser. The first time it starts, the debugger creates a `.rtd/` folder at the root of the repository and saves the observation configuration and records there. Git ignores this folder.

### Step 2: Run your app with instrumentation

**Instrumentation** inserts observation code into the compiled DLL during the build. It does not change your source files. Follow the instructions for your environment.

**Command line (.NET CLI)**

Add the package to the project you want to examine, and run the project as usual.

```
dotnet add package RealtimeDebugger.Instrumentation --prerelease
dotnet run
```

**Visual Studio**

Add the NuGet package `RealtimeDebugger.Instrumentation` (prerelease) to the project you want to examine. Leave the configuration at `Debug` and press F5. You do not need to add anything to the solution or to test projects.

Whether you use the command line or Visual Studio, once you have started the debugger in a repository, Debug builds of the projects that have the package are instrumented automatically. The output of an instrumented build goes to a separate folder, `bin\Rtd\`.

> **You can turn instrumentation off when you are not using it.** Starting the debugger creates `.rtd/instrument.props`, which turns instrumentation on. It stays on after you close the debugger. To turn it off, change `RtdbAuto` to `false` in that file. To turn it on or off for a single build, add `-p:RtdbInstrument=true` or `-p:RtdbInstrument=false`. For the detailed conditions and points to note, see [Which builds are instrumented](docs/en/guide/environments.md#which-builds-are-instrumented).

**Unity**

In the Package Manager, choose **+** → **Install package from tarball...** and select the distributed `com.prota-p.realtimedebugger-<version>.tgz`. Then press **Play**. Your scripts are instrumented automatically every time Unity compiles them. To instrument Player builds, see [Instrument a Unity app](docs/en/guide/setup.md#instrument-a-unity-app).

### Step 3: Observe

When the debuggee starts and connects to the debugger, the code that ran is colored. Click to the left of a line of code to place a Tracepoint on that statement. To try the main features, continue with [Getting started with RealtimeDebugger](docs/en/guide/getting-started.md).

To let an AI agent observe the program too, add a line to `CLAUDE.md` or `AGENTS.md` in your repository that tells the agent to read `.rtd/SKILL.md`, the skill file that the debugger writes. For details, see [Let an AI agent use RealtimeDebugger](docs/en/guide/setup.md#let-an-ai-agent-use-realtimedebugger).

Release builds, publish, pack, CI builds, test projects, and Unity Player builds are not instrumented, and nothing is added to them.

## How much slower it gets

These figures show what to expect when an instrumented program runs connected to the debugger.

| | A typical case | An unfavorable case |
|---|---|---|
| Running | **1.01x** for a Unity game (with rendering) | About 6x for a program that only repeats a computation |
| Building | **1.2x to 1.4x** after editing one file | 1.3x to 1.5x for a full build |

The ratio is larger for code that repeats many cheap computations. For the measurement conditions and the detailed results, see [Performance overhead](docs/en/guide/performance.md).

## Documentation

For the documents under `docs/`, the Japanese versions (`docs/ja/`) are the originals. The main ones are translated into English ([list](docs/en/README.md)). The other documents, such as `.rtd/SKILL.md`, `AGENTS.md`, and `CONTRIBUTING.md`, are in English only.

**For users**

| What you want to know | Document |
|---|---|
| A short tour of the main features | [Getting started with RealtimeDebugger](docs/en/guide/getting-started.md) |
| What it cannot do, and the conditions of each environment | [Environments and constraints](docs/en/guide/environments.md) |
| How much slower it gets | [Performance overhead](docs/en/guide/performance.md) |
| Installing and configuring (the debugger, .NET, Unity) | [Installing and configuring](docs/en/guide/setup.md) |
| The skill file for AI agents | [.rtd/SKILL.md](.rtd/SKILL.md) (the debugger writes it into `.rtd/`) |

**For those interested in how it is built**

These technical documents describe the specifications and internals of RealtimeDebugger. You do not need them to use the tool.

| What you want to know | Document |
|---|---|
| The specifications of the screen, observation, execution control, recording, and AI integration | [Screen](docs/ja/reference/ui/overview.md), [Observation](docs/ja/reference/observation.md), [Execution control](docs/ja/reference/execution-control.md), [Recording](docs/ja/reference/recording.md), [AI integration](docs/ja/reference/ai-integration.md) (all in Japanese) |
| The internal design | [Architecture](docs/en/internals/architecture.md) |
| The approach to security (the threats considered and the risks accepted) | [Threat model](docs/en/security/threat-model.md) |
| The rules for working in this repository (for both people and AI) | [AGENTS.md](AGENTS.md) |

## Roadmap

RealtimeDebugger will grow in the following directions.

- **More clues for investigation**: Bring in what helps with debugging and understanding code, including from breakpoint debuggers and IDEs, in a form that fits RealtimeDebugger
  - For example: why execution got here (the caller and the execution path); when a value changed; recording only when a condition holds; return values and exceptions; slow motion, pausing, and statement-by-statement stepping for the whole debuggee; and jumping to definitions and callers (showing which of the candidates actually ran)
- **Investigating together with AI**: Let people check on the screen what an AI agent found, and pass what they noticed back to the AI
  - For example: a tour that walks you through an execution flow the AI explored beforehand, showing the AI's "look here" on the screen, detecting changes and notifying you, and having an AI build custom views
- **Sharing records and viewing them together**: Let you open a record outside the debugger, and view the same record with people in other places
  - For example: exporting a record as HTML for teaching material or bug reports, comparing the execution before and after a change, following the place another person is looking at, and viewing on a phone
- **Richer views**: Let you notice the overall behavior, and how it changes, at a glance
  - For example: a single view of an entire large codebase, highlighting where the execution changed, small charts of how a value changes over time, and several processes (such as a server and a client) side by side

Features that do not exist yet and known constraints are listed in the [backlog](docs/ja/development/backlog.tsv) (in Japanese). The list is not a commitment to any delivery date.

## How it is developed

A single developer builds this project together with AI agents. How best to develop with AI is itself something the project is still working out along the way.

The rules for AI agents are in [AGENTS.md](AGENTS.md), and the structure of the tests is described in [testing.md](docs/ja/development/testing.md) (in Japanese).

## Feedback and contributing

- Bug reports, feedback, and requests are welcome as issues ([CONTRIBUTING.md](CONTRIBUTING.md)). In a bug report, include code that reproduces the problem, the version, and your environment.
- Pull requests are not accepted for now (the reason is in CONTRIBUTING.md).
- Do not report a vulnerability in an issue; use the private reporting form ([SECURITY.md](SECURITY.md)).

## Related papers

The ideas of observing a program without suspending it and of making it wait at individual statements come from the author's research below.

- Haruto Tanno, Hideya Iwasaki: "Suspend-Less Debugging for Interactive and/or Realtime Programs", 2019 12th IEEE Conference on Software Testing, Validation and Verification (ICST), pp. 194-205, April 2019. [doi:10.1109/ICST.2019.00028](https://doi.org/10.1109/ICST.2019.00028).
- Haruto Tanno, Hideya Iwasaki: "Debugging Method without Suspending Program" (in Japanese), Proceedings of the 35th Conference of Japan Society for Software Science and Technology, August 2018.
- Haruto Tanno: "Design and Implementation of Real-time Debugger for Game Programming" (in Japanese), IPSJ Transaction on Programming, Vol. 1, No. 2, pp. 42-56, 2008.
- Haruto Tanno: "Real-time Debugger in Game Oriented Programming Language kameTL" (in Japanese), Proceedings of the 49th IPSJ Programming Symposium, pp. 17-24, January 2008.

The two 2008 papers built these ideas into the implementation of a language the author designed (a statically typed language with a Java-like syntax and coroutines). The 2018 and 2019 papers implemented them for C# by transforming source code with Roslyn. RealtimeDebugger carries these ideas forward in a new implementation that rewrites the IL of the DLL after the build.

To cite this work, use the first paper (ICST 2019) ([CITATION.cff](CITATION.cff)).

## License

RealtimeDebugger is licensed under the [Apache License 2.0](LICENSE). The notices for the dependencies bundled in the distributed packages are in `THIRD-PARTY-NOTICES.txt` inside each package.
