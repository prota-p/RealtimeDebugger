<!-- translation-of: docs/ja/internals/architecture.md @ 707db967bf403cbd9cff87dbdf5ddded939c7a63 -->

# RealtimeDebugger architecture

This document explains the overall structure of RealtimeDebugger for developers who are reading its code for the first time. It shows which process each component runs in and which folder in the repository contains it. For the internal design of each module and the implementation conventions, see [Documents related to the architecture](#documents-related-to-the-architecture) at the end. This document uses the terms defined in the [glossary](../../ja/concepts/ubiquitous-language.md) (in Japanese).

## Overall structure of RealtimeDebugger

RealtimeDebugger works in three stages:

1. At build time, Transformation inserts observation code (**probes**) into the assemblies of the user's app
2. At runtime, Instrumentation sends Execution Facts from inside the debuggee process
3. The debugger, which runs in a separate process, receives, retains, and displays the Execution Facts

```mermaid
flowchart LR
  subgraph BUILD["Build time"]
    DLL["Compiled<br/>DLL + PDB"]
    T["① Transformation<br/>Inserts probes<br/>Embeds the Map and source code"]
    DLL --> T
  end
  subgraph G["Debuggee process (the user's app)"]
    APP["User's code<br/>(with probes inserted)"]
    I["② Instrumentation<br/>Records and sends Execution Facts<br/>Applies the observation configuration"]
    APP -->|"Probes call"| I
  end
  subgraph D["Debugger process (⑦ Hosts/App)"]
    O["④ Observation<br/>Receives, retains, and records data<br/>Manages the observation configuration"]
    UI["⑤ UI<br/>Displays data on the screen<br/>Accepts user input"]
    CAP["⑥ WindowsScreenCapture<br/>Captures the debuggee's screen"]
    O <--> UI
    CAP --> O
  end
  BR["User (browser)"]
  AI["AI agent"]
  F["Files in .rtd/<br/>session, observation configuration, Recording"]
  T -->|"Instrumented DLL"| APP
  I <-->|"③ Protocol (WebSocket)"| O
  UI <-->|"Screen"| BR
  O <-->|"Control API (HTTP)"| AI
  O <-->|"Reads and writes"| F
  AI -.->|"Reads"| F
  classDef module stroke-width:3px
  class T,I,O,UI,CAP module
```

The diagram shows the components from left to right in processing order. The three outer frames show where the code runs: at build time, in the debuggee process, or in the debugger process. The numbered elements (①–⑦) are RealtimeDebugger modules, and their numbers match those in the table in [Modules](#modules). The unnumbered elements are outside RealtimeDebugger (the user's code, the user, the AI agent, and the files).

### Roles by where the code runs

| Where the code runs | Role |
|---|---|
| At build time | ① Transformation inserts a probe for each statement in the compiled assembly without changing the user's source code |
| Debuggee process | The probes call ② Instrumentation, which continuously records which statements run and also records values at statements that have a Tracepoint. Instrumentation sends the records to the debugger every **tick** (transmission cycle). |
| Debugger process | ⑦ Hosts/App combines ④ Observation, ⑤ UI, and ⑥ WindowsScreenCapture in one executable |

- ① Transformation embeds a table that maps probe numbers to statements (the **Instrumentation Map**) in the same DLL. It also embeds a copy of the source code as of build time (the **Build Snapshot**).
- ② Instrumentation applies the observation configuration that it receives from the debugger without suspending execution. The observation configuration specifies which statements have a Tracepoint, a WaitPoint, or a Watch Expression.
- ④ Observation retains and records the data it receives (**Flight Recorder**) and manages the source of truth for the observation configuration.
- ⑤ UI displays data from Observation on the screen and passes the user's actions to Observation as requests.
- ⑥ WindowsScreenCapture captures the debuggee's screen.

### Interfaces between processes and with external components

| Interface | Description |
|---|---|
| ③ Protocol (WebSocket) | Protocol, which is included in both the debuggee process and the debugger process, defines the format of the messages that the processes exchange |
| Screen | The user views the UI, which is built with Blazor Server, in a browser |
| Control API (HTTP) | AI agents and scripts use the Control API to change the observation configuration and retrieve observation data |
| Files in `.rtd/` | AI agents also directly read the files that Observation writes: the live records (session), the observation configuration, and saved records (Recording) |

- The debuggee sends registration information and observation data to the debugger. The debugger sends the debuggee the observation configuration and requests to release WaitPoints and evaluate expressions.
- The Control API connects to the same instance of Observation as the UI, so the user and the AI agent see the same data.

### Differences between target environments

The architecture is the same in all target environments. Only the way the build starts Transformation differs.

| Target environment | What starts Transformation | Debuggee process |
|---|---|---|
| .NET | An MSBuild target | A .NET process |
| Unity | ⑧ UnityCodeGen, after Unity finishes compiling | The Unity Editor (Play Mode) or Player |
| Blazor WebAssembly | An MSBuild target | WebAssembly in the browser |

In every environment, ② Instrumentation runs inside the debuggee and communicates with the debugger through the same Protocol.

## Modules

Each module corresponds to a folder under `src/` and has the same name as that folder. The following table lists the modules. For the naming conventions for projects and namespaces, see [リポジトリの最上位と名前](../../ja/development/module-structure.md#リポジトリの最上位と名前) (in Japanese).

| # | Module | Where it runs | Responsibilities | Target | Distribution |
|---|---|---|---|---|---|
| ① | `Transformation` | At build time (as a CLI) | Plans instrumentation based on the DLL and PDB, inserts probes, and generates the Instrumentation Map and Build Snapshot | .NET 10 | Bundled with the instrumentation package (`tools/`) |
| ② | `Instrumentation` | Debuggee process | Records and sends Execution Facts, applies the observation configuration, makes threads wait at WaitPoints, and evaluates expressions | .NET Standard 2.0 | NuGet package `RealtimeDebugger.Instrumentation` |
| ③ | `Protocol` | Both the debuggee and the debugger | Defines the messages and the Instrumentation Map format, and transfers data over WebSocket | .NET Standard 2.0 | Bundled with the instrumentation package and the debugger |
| ④ | `Observation` | Debugger process | Receives and retains data, manages the observation configuration, and provides the Flight Recorder, Recording, and Control API | .NET 10 | Bundled with the debugger |
| ⑤ | `UI` | Debugger process | Displays observation data on the screen and accepts user input, using Blazor components | .NET 10 | Bundled with the debugger |
| ⑥ | `WindowsScreenCapture` | Debugger process (Windows only) | Captures the screen for Screenshot | .NET 10 (Windows) | Bundled with the debugger (the debugger loads it at startup) |
| ⑦ | `Hosts/App` | Debugger executable | Only assembles and starts the modules (has no features of its own) | .NET 10 | dotnet tool `RealtimeDebugger` |
| ⑧ | `UnityCodeGen`, `UnityPackage` | Unity Editor | Start Transformation from the Unity build and define the Unity package | Unity | Unity package (UPM) |

The `src/Governance` folder is not a module. It contains the source code for the attributes that the architecture tests reference. For the conventions for these attributes, see [役割タグ規約](../../ja/development/layer-policies.md#役割タグ規約) (in Japanese).

### Dependencies between modules

```mermaid
flowchart TB
  App["⑦ Hosts/App"] --> UI["⑤ UI"]
  App --> Obs["④ Observation"]
  App -.->|"Loads it at startup"| Cap["⑥ WindowsScreenCapture"]
  UI --> Obs
  Cap --> Obs
  Obs --> P["③ Protocol"]
  Ins["② Instrumentation"] --> P
  Tr["① Transformation"] --> P
  U["⑧ UnityCodeGen"] -.->|"Starts it as a child process"| Tr
```

- The arrows show the direction of references. Protocol does not depend on any other module.
- Instrumentation in the debuggee does not reference Observation or UI in the debugger, and neither Observation nor UI references Instrumentation. The debuggee and the debugger share only Protocol.
- Instrumentation keeps dependencies on external packages to a minimum because it runs in the process of the user's app.
- The architecture tests (`tests/Architecture`) verify the dependency rules.

## How the modules work together

This section shows how the modules work together in two typical operations.

### How observation data reaches the screen

The following table shows what happens from the time the debuggee runs a statement until the debugger displays the result on the screen.

| # | Component | Action |
|---|---|---|
| 1 | User's code | The probe calls Instrumentation just before the statement runs |
| 2 | Instrumentation | Instrumentation records the execution of the statement and, if the statement has a Tracepoint, also records values |
| 3 | Instrumentation → Observation | Every tick, Instrumentation combines the records into a single message (`ObservationTickMessage`) and sends it |
| 4 | Observation | Observation updates the latest state of each statement, appends the history for each tick to the Flight Recorder, and also writes it to `.rtd/session/` |
| 5 | UI | The UI receives the updated state and updates the screen (Heatmap colors and Trace Log rows) |

### How the debuggee applies the observation configuration

The following table shows what happens from the time the user sets a Tracepoint on the screen until the debuggee applies the setting.

| # | Component | Action |
|---|---|---|
| 1 | UI | The UI accepts the user's input and asks Observation to add the Tracepoint |
| 2 | Observation | Observation updates the source of truth for the observation configuration and saves the configuration in `.rtd/config/observation/` |
| 3 | Observation → Instrumentation | Observation sends the observation configuration to the connected debuggee |
| 4 | Instrumentation | Instrumentation applies the observation configuration without suspending execution and reports the result to the debugger |

When an AI agent sets a Tracepoint through the Control API, the steps are the same from step 2 onward.

## RealtimeDebugger repository layout

```
src/      Product code (modules and hosts)
tests/    Test projects (by test layer), test libraries, and debuggees for tests
dev/      Development tools (tools/), sample debuggees (samples/), and Unity projects (unity/)
docs/     Documentation (the Japanese versions are the originals)
```

Dependencies go in one direction, from `dev` to `tests` and from `tests` to `src`, so the product code does not reference `tests` or `dev`. For the exceptions, see [リポジトリの最上位と名前](../../ja/development/module-structure.md#リポジトリの最上位と名前) (in Japanese). Developers use `dotnet dev.cs` to build, run tests, and start the debugger.

## Internal structure of the modules

Instrumentation, Observation, and Transformation all divide their code into the same set of layer folders, based on the layered architecture of domain-driven design. Domain contains the data and its rules, and Infrastructure isolates external input and output such as communication, files, and logs.

| Folder | Contents |
|---|---|
| `Public/` | The API that the module exposes to other code (the classes that callers use and the types that the module exposes) |
| `Application/` | Use cases that pass incoming data to Domain and send the results |
| `Domain/` | Types that represent observation data and the observation configuration, and the rules for these types (they do not depend on other layers, communication, or mechanisms for asynchronous processing) |
| `Infrastructure/` | External input and output (WebSocket, files, and logs) |
| `Composition/`, `Config/` | Object composition, constants, and options |

- Domain groups its folders by related concepts (aggregates), not by technical category. For example, `Domain/Models/Processes/` in Observation contains types that represent the state of the connected debuggee and its projects.
- Protocol, UI, WindowsScreenCapture, and Hosts/App do not organize their folders by layer. Protocol groups its folders by kind of contract, and UI groups its folders by screen component.

## Documents related to the architecture

The documents in this table are in Japanese.

| Topic | Document |
|---|---|
| Folder structure and dependency rules for each module | [module-structure.md](../../ja/development/module-structure.md) |
| Rules for organizing the Domain and Application layers (type roles, naming, placement, and concurrent access) | [layer-policies.md](../../ja/development/layer-policies.md) |
| How the debugger retains observation data | [observation-store.md](../../ja/internals/observation-store.md) |
| How Transformation rewrites code (statement selection and probe insertion) | [code-transformation.md](../../ja/internals/code-transformation.md) |
| Contracts for messages and the Instrumentation Map | [protocol.md](../../ja/internals/protocol.md) |
| Design of Inspect and WaitPoint | [inspect-and-waitpoint.md](../../ja/internals/inspect-and-waitpoint.md) |
| Persistence of the observation configuration | [configuration-persistence.md](../../ja/internals/configuration-persistence.md) |
| Internal design of the UI | [ui-internals.md](../../ja/internals/ui-internals.md) |
| Debugger startup, ports that the debugger exposes, distribution, and screen capture | [host.md](../../ja/internals/host.md) |
| Requirements and constraints for each target environment | [environments.md](../guide/environments.md) |
| Conceptual model | [conceptual-model.md](../concepts/conceptual-model.md) |
| Coding conventions and test structure | [coding-standards.md](../../ja/development/coding-standards.md), [testing.md](../../ja/development/testing.md) |
