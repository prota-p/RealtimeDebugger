# RealtimeDebugger documentation

The documents are written in Japanese first ([docs/ja/](../ja/README.md)). The documents that give the whole picture are translated into English. The others exist only in Japanese, and the tables below link to them so that you can see what exists.

A reader belongs to one of two groups. A **user** develops and debugs their own application with RealtimeDebugger. A **developer** develops RealtimeDebugger itself.

## Documents translated into English

| Document | Reader | What it covers | Japanese |
|---|---|---|---|
| [README](../../README.md) | everyone | What RealtimeDebugger is for, how to start, where it is heading | [README.ja.md](../../README.ja.md) |
| [guide/setup.md](guide/setup.md) | users | Installing, the settings, letting an AI agent use the debugger | [ja](../ja/guide/setup.md) |
| [guide/getting-started.md](guide/getting-started.md) | users | A short tour of the main features | [ja](../ja/guide/getting-started.md) |
| [guide/environments.md](guide/environments.md) | users | Supported environments, what is not instrumented, constraints of each environment | [ja](../ja/guide/environments.md) |
| [guide/performance.md](guide/performance.md) | users | How much slower instrumented programs run and build, with the measurement conditions | [ja](../ja/guide/performance.md) |
| [concepts/conceptual-model.md](concepts/conceptual-model.md) | everyone | The abstract model: execution, intent, facts | [ja](../ja/concepts/conceptual-model.md) |
| [concepts/conceptual-model-view.md](concepts/conceptual-model-view.md) | everyone | The abstract model: viewpoint, Focus, projection | [ja](../ja/concepts/conceptual-model-view.md) |
| [internals/architecture.md](internals/architecture.md) | developers | The modules, the direction of dependencies, how the modules work together | [ja](../ja/internals/architecture.md) |
| [security/threat-model.md](security/threat-model.md) | people who check the security | The threats, the safeguards, the accepted risks | [ja](../ja/security/threat-model.md) |

An English translation can be older than its Japanese original. Each translation records the version of the original it was made from, and `dotnet dev.cs docs stale` lists the translations whose original changed afterwards.

## Documents only in Japanese

| Document | Reader | What it covers |
|---|---|---|
| [ja/README.md](../ja/README.md) | developers | Where each kind of document goes, and where to write the reasons for decisions |
| [ja/concepts/ubiquitous-language.md](../ja/concepts/ubiquitous-language.md) | everyone | The glossary. The canonical terms are English |
| [ja/security/threat-model-details.md](../ja/security/threat-model-details.md) | people who check the security | How each safeguard works (Access Token, path checks, limits), and the conditions of each accepted risk |
| [ja/reference/observation.md](../ja/reference/observation.md) | developers, AI agents | The behavior of observation: Heatmap, Tracepoint, what is instrumented |
| [ja/reference/observation-values.md](../ja/reference/observation-values.md) | developers, AI agents | Recording values: Inspect, Trace Value Extent, the grammar of Watch Expression |
| [ja/reference/observation-usage.md](../ja/reference/observation-usage.md) | developers, AI agents | Observation Usage: how much of the limits the observation uses |
| [ja/reference/execution-control.md](../ja/reference/execution-control.md) | developers, AI agents | The behavior of WaitPoint |
| [ja/reference/recording.md](../ja/reference/recording.md) | developers, AI agents | What the records promise, losses, the Flight Recorder, Screenshot |
| [ja/reference/configuration.md](../ja/reference/configuration.md) | developers, AI agents | The observation configuration and its entry points |
| [ja/reference/ai-integration.md](../ja/reference/ai-integration.md) | developers, AI agents | The files in `.rtd/session/` and the meaning of the Control API |
| [ja/reference/ui/overview.md](../ja/reference/ui/overview.md) | developers | The screen: the layout, the panes, Focus |
| [ja/reference/ui/observation-settings.md](../ja/reference/ui/observation-settings.md) | developers | Changing the observation configuration from the screen: the gutter, Observation Sets |
| [ja/reference/ui/operations.md](../ja/reference/ui/operations.md) | developers | The operations on each object, and the menus |
| [ja/reference/ui/problems.md](../ja/reference/ui/problems.md) | developers | How the screen shows problems |
| [ja/reference/ui/trace-log.md](../ja/reference/ui/trace-log.md) | developers | Trace Log |
| [ja/reference/ui/values.md](../ja/reference/ui/values.md) | developers | The rows of the Values tree |
| [ja/reference/ui/focus-place.md](../ja/reference/ui/focus-place.md) | developers | How the place in Focus is kept across runs |
| [ja/internals/observation-store.md](../ja/internals/observation-store.md) | developers | How the debugger keeps the observed facts |
| [ja/internals/inspect-and-waitpoint.md](../ja/internals/inspect-and-waitpoint.md) | developers | How Inspect and WaitPoint run inside the debuggee |
| [ja/internals/configuration-persistence.md](../ja/internals/configuration-persistence.md) | developers | How the observation configuration is saved |
| [ja/internals/code-transformation.md](../ja/internals/code-transformation.md) | developers | How the build instruments the code |
| [ja/internals/protocol.md](../ja/internals/protocol.md) | developers | The protocol between the debuggee and the debugger |
| [ja/internals/ui-internals.md](../ja/internals/ui-internals.md) | developers | The inside of the UI |
| [ja/internals/host.md](../ja/internals/host.md) | developers | The host of the debugger and the capture of screenshots |
| [ja/development/coding-standards.md](../ja/development/coding-standards.md) | developers | How to write code |
| [ja/development/coding-standards-concurrency.md](../ja/development/coding-standards-concurrency.md) | developers | Concurrency and async |
| [ja/development/coding-standards-ui.md](../ja/development/coding-standards-ui.md) | developers | How to write the UI |
| [ja/development/module-structure.md](../ja/development/module-structure.md) | developers | Where each module puts its folders, and what it may depend on |
| [ja/development/layer-policies.md](../ja/development/layer-policies.md) | developers | The rules inside the Domain and Application layers |
| [ja/development/testing.md](../ja/development/testing.md) | developers | The test layers and conventions |
| [ja/development/benchmarks.md](../ja/development/benchmarks.md) | developers | Performance measurement |
| [ja/development/writing-style.md](../ja/development/writing-style.md) | developers | How to write the Japanese documents |
| [ja/development/backlog.md](../ja/development/backlog.md) | developers | How to read the list of items not yet started ([backlog.tsv](../ja/development/backlog.tsv)) |
