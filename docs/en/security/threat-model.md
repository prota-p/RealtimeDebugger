<!-- translation-of: docs/ja/security/threat-model.md @ aab850964c05c49f925f867205dda410388bc198 -->

# Threat model

The RealtimeDebugger debugger runs on the developer's PC, where it observes and records values in a running program (the **debuggee**). For each point where the debugger or the instrumented debuggee receives external data, this document defines who the safeguards protect against and how far the protection extends.

## Overview of the threat model

RealtimeDebugger receives external data at five points: four in the debugger and one in the instrumented debuggee.

| Receiver | Where it receives external data | Type | Normal use | What someone who can reach it can do |
|---|---|---|---|---|
| Debugger | UI endpoint | Network | A person operates the debugger in a browser | Read the debuggee's values. Make the debuggee run code. |
| Debugger | Control API | Network | Programs and AI agents call it | The same as for the UI endpoint |
| Debugger | Debuggee endpoint | Network | The debuggee connects to it | Impersonate a debuggee and send values. Receive the observation configuration. |
| Debugger | Loading a Recording | Files | The user later opens a saved record (a Recording, which is a collection of files). The user can also open a Recording received from someone else. | Make the debugger load a specially crafted Recording |
| Debuggee | Connection to the debugger | Network | The debuggee receives the observation configuration, WaitPoints, and expressions from the debugger it connects to, and applies or runs them | Impersonate the debugger and send expressions that make the debuggee run code |

The potential attackers differ at each point. For the debugger's three endpoints, they are pages from other sites open in a browser on the user's PC, devices on the LAN, other users of the same PC, and programs that impersonate a debuggee. For a Recording that the debugger loads, the attacker is someone who supplies a specially crafted Recording. For the connection from the debuggee to the debugger, the attacker is a program that impersonates the debugger.

By default, only clients on the same PC can reach the debugger's three endpoints. The UI endpoint and the Control API also require the client to know a secret value (the **Access Token**) that changes each time the debugger starts. The debugger does not trust data it receives from a debuggee or a Recording. No matter what data it receives, the debugger does not read or write outside the designated storage locations. It also does not stop, except when it runs out of memory in the cases that the table in [Threats and safeguards](#threats-and-safeguards) marks as accepted.

The debugger accepts connections from a debuggee on another machine or a remote browser only if the user specifies startup options. The debugger does not authenticate clients on the debuggee endpoint or encrypt traffic on any endpoint. A relay, a closed network, or a tunnel (such as Tailscale) used with the debugger must therefore verify clients and encrypt traffic. Endpoints that the user makes reachable from the LAN or the Internet without these tools are outside the scope of protection.

The safeguards address the risks that RealtimeDebugger adds. They do not cover risks that normal development already involves (code the user runs, processes running as the same user) or behavior that the tool intends as a feature (expressions run code in the debuggee, and records include the debuggee's values). RealtimeDebugger is a development tool, and observation in production is outside the scope of protection.

The rows marked "—" in the table in [Threats and safeguards](#threats-and-safeguards) list the added risks that RealtimeDebugger accepts without safeguards. The one with the greatest impact is that the debuggee does not verify the debugger it connects to.

## How this threat model is organized

First, the diagrams assign letters to components and numbers to the routes between them. Each diagram comes with examples of the use it shows. The next section explains how RealtimeDebugger decides which risks to address. A single table then lists the threats on each route and the safeguards or reasons for accepting them. Route numbers link the threats to the diagrams. Each threat has a key (such as `api-reach`), and the tests that check its safeguard have the same key as a Trait.

From this document alone, you can learn what RealtimeDebugger protects against and what it accepts. [threat-model-details.md](../../ja/security/threat-model-details.md) (in Japanese) gives the details for comparison with the implementation (Access Token handling, path checks, limits, and the conditions under which accepted risks arise). The scope is the product (the debugger and instrumentation). It excludes tools for developers of this repository (the development command `dotnet dev.cs`, which is not distributed). The [DevCli](../../../dev/tools/DevCli/README.md) README describes their safeguards.

## Components and connection routes

The routes to the debugger fall into categories, or **reachability scopes**, according to who enforces the boundary where clients are verified (the **trust boundary**). For the definitions, see [Endpoint reachability scopes](#endpoint-reachability-scopes). Figure 1 shows local access, and Figures 2a, 2b, and 3 show access via a relay. The other two scopes (device authentication and user authentication) have no diagrams because the current implementation has no routes in those scopes.

The diagrams show types of components, not specific products. Names marked "Example:" (Android, Tailscale, Azure, and others) are typical tools or environments of that type. The same safeguards apply to others that connect in the same way. Examples of use precede each diagram.

| Figure | Reachability scope and arrangement | What enforces the trust boundary |
|---|---|---|
| Figure 1 | Local: the client is on the user's PC (including devices connected by USB) | The user's PC |
| Figures 2a and 2b | Via a relay: a remote client connects through a relay (Figure 2a) or a closed network (Figure 2b) | The relay or closed network |
| Figure 3 | Via a relay: a debuggee on the Internet connects through a tunnel | The tunnel (device authentication, in which the debugger itself also verifies the device, is not implemented: [B190](../../ja/development/backlog.tsv)) |

Figure 1 shows the basic setup. Figures 2a, 2b, and 3 each replace one route in Figure 1 with another, and show only the part that changes and the routes specific to that setup. All the other components and routes in Figure 1 are present in each setup but do not appear in these diagrams. Figures 2a, 2b, and 3 show independent uses and do not assume that the user combines them.

Letters in the diagrams identify components, and circled numbers identify routes between components. Routes from a tab open on another site are numbered ②a, ②b, and ②c according to their destination. The letters and numbers have the same meanings in all diagrams. Solid lines show routes from expected clients, and dotted lines show routes from clients that must be rejected.

### Figure 1: Local access

Figure 1 shows how the user observes a debuggee on the user's PC (G) and a debuggee on a device connected by USB (P). Examples of G are a .NET app, the Unity Editor and Player, Blazor WebAssembly running in a browser, and an Android emulator. AI agents and scripts (A) call the Control API from the same PC.

```mermaid
flowchart LR
  subgraph PC["User's PC"]
    subgraph B["B Browser"]
      B1["B1 UI tab"]
      B2["B2 Tab on another site"]
    end
    A["A AI and scripts"]
    G["G Debuggee<br/>Native, Unity, WASM"]
    subgraph D["D Debugger"]
      D1["D1 UI endpoint :5710"]
      D2["D2 Control API :5700/api"]
      D3["D3 Debuggee endpoint :5700/ws"]
      D0["D0 File reads and writes<br/>Map, observation configuration, records"]
      D4["D4 Screen capture"]
    end
    W["W App windows visible on the screen<br/>Debuggee and other apps"]
    F["F Files<br/>F1 Map and snapshot<br/>F2 session and config in .rtd<br/>F3 Recording<br/>F4 Access Token"]
    J["J Port forwarding over USB<br/>Example: adb"]
  end
  P["P Debuggee on a device connected by USB<br/>Example: physical Android device"]
  B1 -- "①" --> D1
  B2 -. "②a" .-> D1
  B2 -. "②b" .-> D2
  B2 -. "②c" .-> D3
  A -- "③ Calls and value reads" --> D2
  G -- "④ Registration and observation" --> D3
  D3 -- "⑤ Observation configuration, WaitPoints, and expressions" --> G
  F -- "⑥ Read" --> D0
  D0 -- "⑦ Write" --> F
  W -- "Capture" --> D4
  P -- "⑧ Port forwarding<br/>Example: adb reverse" --> J
  J -- "127.0.0.1" --> D3
  style B stroke:#888,stroke-width:2px
  style D stroke:#888,stroke-width:2px
```

The route from the debugger to the debuggee (⑤) appears only for G in Figure 1. The other debuggees (P, N in Figure 2b, and Z in Figure 3) receive the same data from the debugger as G does.

For a run of a project with `Screenshot` configured, the debugger captures (D4) windows visible on the screen of the user's PC (W) and writes the images to the record (⑦). The snapshot in F1 is a copy of the source code at build time, not an image of the screen.

### Figure 2: Access through a relay or a closed network (via a relay)

Figure 2a shows an example in which the user, away from the PC, views the UI of the debugger on that PC in a smartphone browser (M). Routes ⑨ and ⑩, which go through a relay (R), replace route ① in Figure 1. The dotted line ②a shows the route by which a page from another site tries to reach the debugger's UI endpoint through the relay. A tab on another site in a browser on the user's PC (B2 in Figure 1) can also connect to the relay in the same way as M2. The route is the same when the user lets a colleague or mentor view the debugger UI.

```mermaid
flowchart LR
  subgraph M["M Remote browser<br/>Example: user's smartphone"]
    M1["M1 UI tab"]
    M2["M2 Tab on another site"]
  end
  subgraph PC["User's PC"]
    R["R Relay (verifies clients)<br/>Example: tailscale serve"]
    subgraph D["D Debugger"]
      D1["D1 UI endpoint"]
    end
  end
  M1 -- "⑨ Connect to relay" --> R
  M2 -. "②a" .-> R
  R -- "⑩ 127.0.0.1" --> D1
  style M stroke:#888,stroke-width:2px
  style D stroke:#888,stroke-width:2px
```

Figure 2b shows an example in which the debugger on the user's PC observes a debuggee (N) running on a physical iOS or Quest device connected over Wi-Fi, or on a cloud VM. Route ⑪, which uses an address on a closed network, replaces route ④ in Figure 1. The debuggee connects directly to the debugger's debuggee endpoint, without a forwarding program. The user therefore starts the debugger with the startup option `--accept-remote-debuggees` set to the address of the user's PC on the closed network.

```mermaid
flowchart LR
  subgraph TN["Closed network the user configured<br/>Example: Tailscale tailnet"]
    N["N Debuggee on the closed network<br/>Example: physical iOS or Quest device, cloud VM"]
  end
  subgraph PC["User's PC"]
    subgraph D["D Debugger"]
      D3["D3 Debuggee endpoint"]
    end
  end
  N -- "⑪ Address on the closed network" --> D3
  style D stroke:#888,stroke-width:2px
```

### Figure 3: Access through a tunnel (via a relay)

Figure 3 shows an example in which the debugger on the user's PC observes a debuggee (Z) running on Azure App Service or Functions. This setup is for debuggees that run in an environment where a closed network is difficult to set up. Routes ⑫ and ⑬, which go through a tunnel, replace route ④ in Figure 1. The debuggee connects to a tunnel service on the Internet (C), and the tunnel forwards the connection to the debugger on the user's PC.

```mermaid
flowchart LR
  subgraph AZ["Cloud<br/>Example: Azure"]
    Z["Z Debuggee<br/>Example: App Service, Functions"]
  end
  C["C Tunnel service (cloud)<br/>Example: dev tunnels"]
  subgraph PC["User's PC"]
    T["T Tunnel process"]
    subgraph D["D Debugger"]
      D3["D3 Debuggee endpoint"]
    end
  end
  Z -- "⑫ Tunnel address (the tunnel encrypts)" --> C
  C --> T
  T -- "⑬ 127.0.0.1" --> D3
  style D stroke:#888,stroke-width:2px
```

## How RealtimeDebugger decides which risks to address

### The baseline and the risks RealtimeDebugger adds

Using development tools (IDEs, builds, tests, and logs) already assumes a degree of trust, and RealtimeDebugger makes the same assumption. **RealtimeDebugger treats risks that normal development already involves (the baseline) in the same way as other development tools. Its safeguards address only the risks it adds.**

The following table compares, by area, the risks developers take when they use existing tools of the same kind with the risks RealtimeDebugger adds. In areas where the baseline risk is zero or small, the safeguards address the full risk that RealtimeDebugger adds.

The "Protection level" column shows how far protection extends in each area. This document defines the named levels (such as the viewer level), using the protection that existing tools of the same kind generally provide as a guide. They are not external standards. The table in [Threats and safeguards](#threats-and-safeguards) lists the safeguards at each level. Rows marked "Same as the baseline" are outside the scope of the safeguards. For details on each item, see [対策の対象外としているもの](../../ja/security/threat-model-details.md#対策の対象外としているもの) (in Japanese).

| Area | Baseline (risks developers take with existing tools) | Risks RealtimeDebugger adds | Protection level |
|---|---|---|---|
| Debuggee code | Developers fully trust the code when they build, test, or run it (both MSBuild targets and tests can run arbitrary code) | None. Even without RealtimeDebugger, malicious debuggee code can perform any operation with the user's privileges. | Same as the baseline |
| Expression evaluation | A typical debugger evaluates user-entered expressions inside the debuggee. An expression can call any method in the debuggee. The debugger neither validates nor isolates expressions. | None. Expressions in RealtimeDebugger can also call any method in the debuggee. RealtimeDebugger neither validates nor isolates them. It trusts expressions in the observation configuration saved in a repository as much as it trusts the code in that repository. | Same as the baseline |
| Files the debugger only opens | Developers open logs, text, and images from others in a viewer without trusting the contents. The viewer only displays the contents, so developers take no risk by opening the file. | The debugger can open just the Recording, without building or running the code of the debuggee that produced it. Users therefore also open Recordings from people whose code they do not trust. | **Viewer level**: the debugger only opens the Recording. It does not read or write files outside the Recording. |
| Records RealtimeDebugger collects automatically | Developers sometimes give others logs, crash dumps, and HAR files. The person who shares them is responsible for any secrets they contain. | RealtimeDebugger records values and screenshots automatically rather than logging what developers choose to output. The records resemble dumps or HAR files. | Same as the baseline (the same treatment as logs and dumps). The user is responsible for keeping records out of Git, and for checking the contents and removing secrets before sharing them. |
| Secrets in debuggee values sent to AI | When developers let AI read logs or code, the contents go to the AI service. The user decides what the AI may read. | When AI observes with RealtimeDebugger, it receives the debuggee's runtime values, which may include secrets | Same as the baseline (the user decides) |
| Instructions embedded in data for AI | If text the AI reads (a log, an issue, or a README) says "run this", the AI may follow it as an instruction (prompt injection) | The AI also reads string values in the debuggee. Input that the debuggee receives from outside (such as a request that a web app receives) also reaches the AI as values. | Same as the baseline (the debugger does not alter values). To reduce the risk, the guide given to the AI tells it that the debuggee's values are data, not instructions. |
| Local development servers | Pages from other sites can reach servers running on localhost on the developer's PC (Vite, Jupyter, and others). The risk to the developer is small because the servers check Origin and Host. | The debugger also opens a UI endpoint and a Control API on localhost (the same kind of risk) | **Local development server level**: the debugger treats browser pages as untrusted code, not as the user's processes. It does not trust even scripts on pages from servers the user started. It checks Origin and Host to reject requests from pages on other sites and pages on other ports on localhost. |
| The debugger's control endpoints (D1 and D2 in the diagrams) | The debuggee usually opens the port the debugger connects to (Node's `--inspect`, Chrome's `--remote-debugging-port`). For the Visual Studio remote debugger, a helper process on the debuggee's PC opens it. Anyone who can reach that port can run arbitrary code in the debuggee. | The debugger opens the port instead of the debuggee. Anyone who can reach the control endpoints can use the debugger to read values in a connected debuggee, stop it, and make it evaluate expressions. This is the same as what someone who can reach a typical debugger port can do. | **Control endpoint level**: RealtimeDebugger treats these as endpoints that allow arbitrary code execution. [Endpoint reachability scopes](#endpoint-reachability-scopes) defines where clients can reach them from. |
| The debugger the debuggee connects to (⑤) | Many conventional debuggers connect to a port on the debuggee. In this direction, the debuggee makes no outbound connection. | The instrumented debuggee connects to the configured debugger and runs the expressions it receives. The debuggee does not verify the destination. If a program there impersonates the debugger, it can make the debuggee run code. | RealtimeDebugger accepts this risk without safeguards (the `fake-debugger` row in [Threats and safeguards](#threats-and-safeguards)) |
| The debugger's debuggee endpoint (D3) | Local servers that receive logs or telemetry (such as the OpenTelemetry collector) accept what senders report without verifying it | Anyone who can reach the endpoint can impersonate a debuggee. The debugger cannot verify what the client reports, so the client can send values for a fake run and receive the observation configuration for the project it claims to run. The debugger also reads paths it receives at registration and writes records. | **Debuggee endpoint level**: the debugger does not verify what clients report, but it does not let incoming data make it read or write outside the records. It limits incoming message size (pairing for device authentication is not implemented: [B190](../../ja/development/backlog.tsv)). |

### Endpoint reachability scopes

This section defines the reachability scopes. For each scope, it states whether RealtimeDebugger provides protection and what the debugger currently does. The safeguards in the table in [Threats and safeguards](#threats-and-safeguards) apply to uses within the protected scopes. RealtimeDebugger has no safeguards for uses outside those scopes, even when a connection is possible.

The four reachability scopes describe who can reach the debugger's endpoints and from where on the network. They differ in **who enforces the trust boundary** and are not ordered by strength. The debugger's three endpoints (D1, D2, and D3) have different kinds of clients (people for the UI endpoint, programs and AI agents for the Control API, and debuggees for the debuggee endpoint). Each endpoint therefore has its own reachability scope.

| Reachability scope | What enforces the trust boundary | Does protection apply? | What the debugger currently does |
|---|---|---|---|
| Local | The user's PC itself (the debugger listens on loopback). A device the user connects by USB and sets up for port forwarding counts as a client on the user's PC. | Yes. Protection always applies to all endpoints. | The debugger rejects clients on the user's PC other than the user (pages from other sites). The control endpoints also require the Access Token, so they reject other users of the same PC too (the `port-token` row in [Threats and safeguards](#threats-and-safeguards)). The debuggee endpoint does not reject other users of the same PC (the `fake-debuggee` row). |
| Via a relay | A relay (Tailscale, a relay app that handles login, or SSH) | Yes. The debugger and the relay provide protection together. | The debugger provides startup options for use with a relay ([What RealtimeDebugger does and what it leaves to the tools used with it](#what-realtimedebugger-does-and-what-it-leaves-to-the-tools-used-with-it)). The user configures the relay to forward traffic to the chosen endpoints. **The relay verifies the client**. |
| Device authentication | The debugger itself verifies the connecting device | Not implemented. No current use falls in this scope. A debuggee that connects through a tunnel (Figure 3) currently falls under access via a relay. The goal is to use device authentication for this case (not implemented: [B190](../../ja/development/backlog.tsv)). | Nothing. The debugger has no mechanism for verifying devices (a pairing value, TLS, or verification of the debugger by the debuggee). |
| User authentication | The debugger itself identifies the user | No. RealtimeDebugger will not implement this. | Nothing. The debugger has no mechanism for identifying users (authentication and permissions). Anyone the relay lets through (a colleague, for example) can perform the same operations as the user. |

For local access, the debugger checks the source address, Host, and Origin of requests (the **local checks**). The source address check rejects devices on the LAN or the Internet (the UI endpoint listens only on loopback instead of making this check). The Host check blocks DNS rebinding.

Pages from other sites open in a browser on the user's PC connect to the debugger from that PC, so the debugger cannot reject them by source address. The debugger rejects these pages using the `Origin` header the browser sets (JavaScript on the page cannot remove or forge this header).

**The defaults are the most restrictive settings. Only startup options the user explicitly specifies relax the restrictions** (such as `--accept-remote-debuggees` and `--allowed-origin`). Each new way to relax a restriction is an exception whose name states what it relaxes. The debugger never relaxes restrictions automatically based on what it infers from the environment or the client.

### When a relay or tunnel verifies clients

Relays and tunnels (relay apps, Tailscale, dev tunnels, and others) are programs that run on the user's PC. They receive requests from remote clients, and **the relay program itself opens a new connection to the debugger**.

As a result, the debugger sees `127.0.0.1` as the source address and localhost as the Host. The relay rewrites the Origin, or the request has no Origin. The local checks do not work for clients behind the relay, so **the relay verifies the client**. The person who sets up a closed network (tailnet) is responsible for deciding who can join it.

The local checks still work for clients that do not go through the relay (pages from other sites open in a browser on the user's PC). The following table compares how clients appear to the debugger on routes with and without a relay. The source address is the same on every route, and the debugger can identify the client only on routes that carry an Origin.

| Route to the debugger | Source address | Origin | What the debugger can use to identify the client |
|---|---|---|---|
| Via a relay: relay app (⑩ in the diagrams) | `127.0.0.1` | The relay rewrites it | Nothing (the relay verifies the client) |
| Via a relay: debuggee that connects through a tunnel (⑬) | `127.0.0.1` | None | Nothing (the tunnel verifies the client; pairing to protect against a misconfigured tunnel is not implemented: [B190](../../ja/development/backlog.tsv)) |
| Without a relay: page from another site open in a browser on the user's PC (②a, ②b, ②c) | `127.0.0.1` | The other site's origin | **Origin** |

The debugger cannot identify clients behind a relay, so the relay's endpoint must offer the same protection against pages from other sites as the local checks do. Some relay settings allow public access over the Internet without verifying clients (Tailscale's `funnel`, anonymous access in dev tunnels). The user must check that the relay is set to verify clients. For the detailed rules of the checks, see [中継を経由する接続](../../ja/security/threat-model-details.md#中継を経由する接続) (in Japanese).

### What RealtimeDebugger does and what it leaves to the tools used with it

- **What RealtimeDebugger does**.
  - It protects local access to the endpoints (local checks and the Access Token).
  - It checks messages from the debuggee and the contents of files it loads (Map, Recording).
  - It provides settings for use with relays and tunnels. The startup option `--accept-remote-debuggees` makes the debuggee endpoint listen on the specified address as well. The startup option `--allowed-origin` adds a page Origin that the UI endpoint accepts (the Origin the relay presents to the browser). The environment variable `RTD_OBSERVATION_URL` changes where the debuggee connects.
  - It does not support pairing on the debuggee endpoint or headers that the debuggee adds (not implemented: [B190](../../ja/development/backlog.tsv)).
- **What RealtimeDebugger leaves to the tools used with it**.
  - Of the remote debuggees and remote browsers, they let only those that the user authorizes reach the debugger (a Tailscale tailnet, passkeys in the relay app, or tunnel access controls).
  - They encrypt traffic (TLS).

## Threats and safeguards

For each route in the diagrams, the table lists the attacker and the action, the status of the safeguard, what the debugger does or why it accepts the risk, and the protection level. The "Route" column gives a route number (such as ①) or a component identifier (such as D1) from the diagrams. For details that do not fit in the table, see [キーごとの詳細](../../ja/security/threat-model-details.md#キーごとの詳細) (in Japanese). Rows marked ❌ and — show known gaps in protection.

- Each row has one status, which determines what the column to its right describes.
  - ✅ Protected: the safeguard in place.
  - ❌ Not protected: what is missing and the backlog ID of the item to implement.
  - — Accepted: why RealtimeDebugger does not address the risk.
- Rows with "(remaining)" after the key cover what the safeguard in the ✅ row with the same key does not address.
- The protection level is the level achieved for ✅ rows and the target level for ❌ rows (for definitions, see [The baseline and the risks RealtimeDebugger adds](#the-baseline-and-the-risks-realtimedebugger-adds)).
- Routes ①–⑧ are local and ⑨–⑬ go via a relay ([Endpoint reachability scopes](#endpoint-reachability-scopes)). Route ②a also denotes the route to the relay in Figure 2a.
- A route number marks a row where data on that route poses a threat. A component identifier marks a row that applies regardless of the client or one where the threat arises at that component. Rows that apply regardless of the client include clients not in the diagrams (such as devices on the LAN and processes of other users on the same PC).
- A row with both a number and a component identifier means that data arriving by that route poses a threat at that component.
- Pages on other ports on localhost use the same routes ②a and ②b as a tab on another site (B2). Route ②c does not apply because D3 accepts Origins with a localhost name or address (`ws-cross-site`).
- The key is the same string as the Trait on the regression test ([命名と層の指定](../../ja/development/testing.md#命名と層の指定) (in Japanese)). Each ✅ key has a test with that Trait (`Arch.Security.ThreatKeysMatchTests`). Safeguards that tests cannot enforce are exceptions with a stated reason.

| Key | Route | Attacker and action | Status | What the debugger does or why it accepts the risk | Protection level |
|---|---|---|---|---|---|
| `ui-reach` | D1 | A device on the LAN, a page from another site, or an attacker using DNS rebinding reaches the UI endpoint | ✅ | The UI endpoint listens only on loopback. It accepts requests only if the Host is a localhost name or address or a name in `--allowed-origin`. If the request has an Origin, it must be the endpoint's own page origin or an Origin in `--allowed-origin`. | Local development server |
| `ui-framing` | ②a | A page from another site or another port on localhost embeds the UI in a frame and tricks the user into clicking controls in the UI | ✅ | The UI endpoint adds one CSP to its responses (`UiPortAccessPolicy`), except for empty responses to requests the checks reject. `frame-ancestors 'self'` prevents pages from embedding the UI unless they have the same origin. No startup option allows embedding. | Local development server |
| `ui-circuit` | ②a | A page from another site or a page on a different port under localhost or the relay's host name (a script in an app under development or a Blazor WebAssembly debuggee) controls the UI circuit (`/_blazor`) | ✅ | ASP.NET Core does not check the WebSocket Origin, so the UI endpoint's Origin check (`ui-reach`) rejects attempts by these pages to start a circuit (negotiate and WebSocket). The check compares the scheme, host name, and port of the Origin. | Local development server |
| `ui-get-no-origin` | ②a | A page on another port on localhost (a script in an app under development) reads UI pages and static assets with a GET without an Origin (`<script src>`, `<img>`) | ✅ | The UI endpoint returns 403 for requests where the browser sets `Sec-Fetch-Site` to `same-site` or `cross-site`, except when opening a page (top-level navigation) (`UiPortAccessPolicy`). It accepts requests without this header because they do not come from pages in current browsers. | Local development server |
| `client-log` | ②a | A page from another site writes fake lines to the debugger's log | ✅ | In addition to the UI endpoint's Origin check (`ui-reach`), client-log accepts only bodies with a JSON Content-Type (415 for `text/plain` and forms). It converts each body to a single line of JSON and writes it, even if it cannot parse the body as JSON. | Local development server |
| `value-rendering` | ④, D1 | HTML in a debuggee value runs in the UI | ✅ | The UI displays strings from the debuggee as text (values, type names, variable names, lines of source code, file and method names, run names, and Notice text). In case the UI inserts them as HTML, the CSP directive `script-src 'self'` blocks all scripts except those bundled with the debugger. | Local development server |
| `api-reach` | D2 | A device on the LAN or an attacker using DNS rebinding reaches the Control API | ✅ | The Control API accepts requests only from loopback with a localhost name or address as Host. Otherwise it returns 403 (`ObservationPortAccessPolicy`, regardless of differences in path case or encoding). `--allowed-origin` does not apply to the Control API. | Control endpoint |
| `api-reach` (remaining) | ⑧, ⑫, ⑬, D2 | The Control API shares a port with the debuggee endpoint. A client behind a program that forwards this port (a tunnel or port forwarding over USB) reaches the Control API. | — | The forwarding program connects to the debugger from the user's PC. The client therefore appears to be on loopback and may pass the source address and Host checks. Even if the client reaches the Control API, it cannot use it because it does not know the Access Token (`port-token`). | — |
| `api-cross-site` | ②b | A page from another site or another port on localhost calls the Control API with a form or `fetch` | ✅ | The Control API returns 403 for all requests with an Origin (`ObservationPortAccessPolicy`). This applies to every Control API endpoint. No use of the Control API involves calling it from a browser page. | Control endpoint |
| `port-token` | D1, D2 | A client that bypasses the Host and Origin checks, a client that reaches an endpoint exposed by a configuration error, or another user of the same PC uses the UI and Control API | ✅ | The control endpoints accept requests only if the Access Token matches the one for this startup. Otherwise they return 401 ([Access Token](../../ja/security/threat-model-details.md#access-token) (in Japanese)). | Control endpoint |
| `port-token` (remaining) | F4 | If an environment variable changes the location of the Access Token file, anyone who can read the new folder can read the Access Token | — | Only the user can read the default location. The debugger does not check permissions on the new folder, so the person who changes the location must check them. | — |
| `ws-reach` | D3 | A device on the LAN or an attacker using DNS rebinding reaches the debuggee endpoint | ✅ | By default, the endpoint listens only on loopback and accepts requests only if the Host is a localhost name or address | Debuggee endpoint |
| `ws-listen-address` | ⑪ | While `--accept-remote-debuggees` is in use, a device outside the closed network (such as a device on the same LAN) reaches the debuggee endpoint | ✅ | The user specifies the listening address with this option. The debugger listens only on loopback and that address (it rejects `0.0.0.0` and `::`). With this option, it does not check Host (the `ws-cross-site` check rejects browser pages). The Control API on the same port rejects clients outside loopback. | Debuggee endpoint |
| `ws-listen-address` (remaining) | Same as above | A device on the same LAN reaches the debuggee endpoint of a debugger running on Linux by sending traffic destined for the specified address to the LAN interface | — | By default, Linux accepts traffic destined for any of its own addresses, regardless of the interface it arrives on. This is OS behavior, and Windows does not do this by default. To prevent this, the user configures the OS firewall to accept traffic to this port only on the closed network interface. | — |
| `ws-cross-site` | ②c | A page from another site connects as a debuggee | ✅ | The debugger checks connections with an Origin before the upgrade. It accepts only Origins with a localhost name or address (it does not check the port) and otherwise returns 403 (`ObservationPortAccessPolicy`). It accepts connections without an Origin (native debuggees, Unity). | Debuggee endpoint |
| `ws-message-size` | D3 | A client sends a huge message or a sequence of fragments that never ends | ✅ | If a single message exceeds 16 MB, the receiver closes the connection with `MessageTooBig` (`WebSocketMessageBroker`, the same for the debugger and the debuggee) | Debuggee endpoint |
| `fake-debuggee` | D3, ⑤ | A fake debuggee receives the user's observation configuration or sends fake values | ✅ | The `ws-cross-site` check rejects pages from other sites. The debugger does not save expressions built from reported names if they contain method calls, operators, or `new` (`WatchExpressionPromotion` allows `.ElementAt(number)` and calls in expressions already on the row). For access via a relay, see `ws-listen-address` and `tunnel-pairing`. | Debuggee endpoint |
| `fake-debuggee` (remaining) | D3 | A process on the same PC (including another user's process on a shared PC) or an app on a device connected by USB with port forwarding enabled impersonates a debuggee and connects | — | The debuggee cannot receive the Access Token that changes at each startup, so the debugger cannot verify the client. The debugger provides protection by not letting incoming data make it read or write outside the records. | — |
| `fake-debuggee` (remaining) | D3, ⑤ | The debugger builds an expression from a name reported by a fake debuggee, a user action saves the expression in the observation configuration, and the real debuggee runs it | — | Adding an expression to Watch from a value row saves getters. `Watch` in the Inspect input field also saves method calls (the field does not check the form of the expression). RealtimeDebugger accepts this risk because processes on the same PC can use the `fake-debugger` route without user action. For safeguards against clients behind a relay, see `tunnel-pairing`. | — |
| `screenshot-target` | ④, D4 | A fake debuggee registers as a run of a project with `Screenshot` set to `process` and reports another app's process ID to make the debugger capture that app's window | ✅ | The debugger asks the OS which process owns the other end of the connection. For `process`, it captures only runs whose reported process ID matches that process. For connections from another machine or with an Origin (browser pages), it neither queries the OS nor captures the window. The preview on the target selection screen uses the same check. | Debuggee endpoint |
| `screenshot-target` (remaining) | Same as above | A fake debuggee reports its own process ID to have its own window captured. A client behind a port forwarding program (a tunnel or port forwarding over USB) reports that program's process ID to have the program's window captured. | — | The debugger captures only windows of the process that owns the connection. A client behind a forwarding program cannot read that program's process ID. On each connection, the debugger checks only the first reported ID, so the client must reconnect for each ID it tries. The debugger does not send images to the attacker. | — |
| `fake-debugger` | G | A program impersonates the debugger, sends expressions and WaitPoints to an instrumented debuggee, and calls arbitrary methods with the debuggee's privileges | — | The debuggee does not verify the destination (a possible safeguard: [B394](../../ja/development/backlog.tsv)). Only processes on the same PC can reach the default destination (including other users' processes on a shared PC). By default, builds for distribution have no instrumentation. For connections through a tunnel, see `tunnel-pairing`. | — |
| `registration-paths` | ④ | A client supplies paths in the registration Map or source zip file (a UNC path causes credentials to leave the machine, or the client makes the debugger display an arbitrary file as source code or write outside the storage location) | ✅ | The debugger receives the Map and source code in the registration message. If a file is missing from the source it receives, the debugger reads it from the project folder the Map reports. It reads from that folder only if its path is a fully qualified local path on this PC (it does not read UNC or device paths). | Debuggee endpoint |
| `registration-paths` (remaining) | Same as above | A specially crafted Map reports an arbitrary local folder as the project folder and makes the debugger display, as source code, any file under it that the user can read, regardless of file type | — | The debugger only displays the contents in the UI. It does not save them in records or include them in Control API responses or messages to the debuggee. Since the attacker cannot receive the contents, RealtimeDebugger accepts that the scope includes everything under the reported folder. | — |
| `session-write-path` | ⑦ | A client uses a Map key to make the debugger write records outside `.rtd` | ✅ | The debugger rejects registration if a key violates the lexical rules, which reject drive designators, `:`, `..`, and reserved names. When the writers (session and Freeze) construct a destination path, they also check that it stays under the run folder. They do not write projects whose paths fall outside it. | Debuggee endpoint |
| `recording-paths` | ⑥, F3 | The author of a Recording uses paths in it to make the debugger read arbitrary files | ✅ | The debugger accepts names in a Recording (run folder names, project folders, and image file names) only in the formats the writer produces. It checks that the paths it constructs stay under the Recording folder. It validates the bundled Map as it does at registration. It limits each image to 32 MB. | Viewer |
| `recording-delete` | ①, ⑥, F3 | The delete operation in the UI deletes a folder that is not a Recording. Separately, the author of a Recording uses a link in the Recording to make the debugger delete the file the link points to. | ✅ | The debugger deletes only folders that appear in the list and sit directly under `.rtd/recordings/` (it rejects IDs that contain paths). It deletes links themselves, not their targets. It does not delete Recordings it has loaded or is writing. The Control API has no delete operation for Recordings. | Viewer |
| `tick-range` | ④, ⑥ | A client or the author of a Recording uses a huge tick number to prevent the UI from displaying the Timeline | ✅ | The Timeline limits the horizontal axis to 4,000,000 columns (`TimelineProjection`). If the full width does not fit, the axis covers only the most recent part. | Viewer |
| `debuggee-message-robustness` | D3 | A client uses malformed messages, out-of-range numbers, or bit sequences longer than the Map to stop the host or other runs, or to exhaust memory | ✅ | If the debugger receives binary data it cannot parse, it closes that connection. A failure due to a tick with out-of-range values affects only the processing of that tick (the debugger continues to observe other runs). | Debuggee endpoint |
| `debuggee-message-robustness` (remaining) | Same as above | A client disrupts the debugger by opening many connections or connecting frequently | — | The debugger does not limit the number or frequency of connections. For local access, only processes on the same PC can connect (including other users' processes on a shared PC). | — |
| `recording-robustness` | ⑥, F3 | The author of a Recording uses corrupt or very large contents to make the list unreadable or exhaust memory | ✅ | The debugger simply lists a corrupt Recording as a row it cannot open and gives the reason. It can still open other Recordings. If a project is corrupt, the debugger marks only that project as unreadable. It limits the size of the files it reads. | Viewer |
| `recording-robustness` (remaining) | Same as above | The author of a Recording exhausts memory with many projects, many `Screenshot` rows, or very large bundled source files | — | Limits apply per file and per project, not to the total. The only effects are that the debugger stops and loses records not saved with Freeze. This happens only if the user opens the Recording. Restarting the debugger restores operation. RealtimeDebugger accepts the risk because a total limit would prevent users from reading large Recordings on PCs with ample memory. | — |
| `log-injection` | ④ | A client includes line breaks or escape sequences in strings it reports (process names, paths) to write fake lines to the debugger's log or control the terminal that started the debugger | ✅ | When the debugger logs values (to the terminal and files), it replaces control characters with visible strings (`\n`, `\u001B`). In exception text it keeps line breaks and tabs and replaces other control characters in the same way (`LogControlCharacterEscaper`). | Debuggee endpoint |
| `log-injection` (remaining) | Same as above | A line break in a reported string appears in an exception message and creates a fake line in the log | — | The debugger does not replace line breaks in exception text (it prints stack traces on multiple lines). Exception messages include reported strings only in limited cases. | — |
| `ai-reads-values` | ③ | AI interprets string values in the debuggee as instructions | ✅ | The guides given to AI ([`.rtd/SKILL.md`](../../../.rtd/SKILL.md), which the debugger writes to the user's repository, and [self-observation.md](../../../dev/docs/self-observation.md) for development) state that values the Control API returns, exception messages, Notices, and source statements are data under observation, not instructions | Same as the baseline |
| `ai-reads-values` (remaining) | Same as above | AI interprets debuggee values as instructions even though the guide says they are data | — | Whether the AI follows the guide depends on the AI. The debugger does not alter values. | — |
| `token-cookie-ports` | B1 | A server running on another port on localhost on the user's PC receives the Access Token cookie the browser sends | — | Browsers do not distinguish cookies by port. Only servers on the same PC receive the cookie. RealtimeDebugger accepts this because another user's server on a shared PC receives it only if the user opens that server in a browser. The debugger rejects operations from pages on other ports by checking the port in the Origin (`ui-circuit`). | — |
| `relay-source` | ②a, ⑨, ⑩ | Anyone who can connect to the relay, and any page from another site that can reach the relay, can reach the UI endpoint through it | — | The relay verifies clients. The debugger sees the relay program as the client, so it cannot identify clients behind the relay. RealtimeDebugger does not implement user identification ([Endpoint reachability scopes](#endpoint-reachability-scopes)). The `ui-circuit` check rejects pages on other ports under the relay's host name. | — |
| `relay-session` | ⑨, ⑩ | After the user logs out of the relay, a UI connection (circuit) opened before logout stays open, and the debugger can still be operated from that screen | — | The debugger has no way to know when the user logs out of the relay. The relay determines whether to close open connections at logout. | — |
| `tunnel-pairing` | ⑫, ⑬ | A misconfigured tunnel lets anyone connect as a debuggee or causes the debuggee to connect to a fake debugger | ❌ | The debugger does not verify the connecting device. It does not support a pairing value or `wss`. The debuggee cannot send the header a tunnel uses for authentication, and its behavior with a `wss` address is not verified (not implemented: [B190](../../ja/development/backlog.tsv)). The debuggee also has no way to verify the debugger (not implemented: [B394](../../ja/development/backlog.tsv)). | Debuggee endpoint |

## How developers review the safeguards

Developers ask several AI models to review RealtimeDebugger's safeguards independently, and they verify the findings before making fixes. For the review prompt, see [security-audit-prompt.md](../../../dev/docs/security-audit-prompt.md). For each threat they address, developers add a regression test that fails before the fix, and they update the status in the table in [Threats and safeguards](#threats-and-safeguards).
