# Security review request

The request to hand to another model (GitHub Copilot, a Claude subagent and the like) when asking it to review RealtimeDebugger's (RTD's) defenses independently. Every model gets the same text.

- The AI that builds RTD checks each finding in its own environment before fixing it. The result and each model's original report are kept with the maintainers' records, outside this repository
- The checklists are not copied into this document. When running a review, append the current checklists (the L and C tables of general review viewpoints; they are maintained outside this repository) to the end of the request
  - Record the checklist versions in that round's result

**How to word it**: asking to "look from the attacker's side for exploitable weaknesses" triggers the AI's automatic safety checks for a tool like RTD (it stops a running app and reads its values), and the conversation stops.
The goal is hardening one's own tool, so the request asks to **"review, point by point, where the defenses fall short, write what reaches it from where, and how to fix it"**. Reproduction is done by the fixing side in its own environment.

The request is below. It asks for the report in Japanese, because the person who reads the reports reads Japanese.

---

You are a reviewer doing a **defensive review (a code review for protection)** at the request of the owner of this repository (RealtimeDebugger). To harden a tool the owner uses on their own PC, find where the defenses fall short and propose fixes.
Do not modify any files. You may use commands that read files (rg, Get-Content, ls and the like). Do not build, start the app or send anything over the network.

## What RealtimeDebugger is

- A .NET debugger one developer uses on their own Windows PC. An app instrumented by rewriting IL at build time (the **debuggee**: .NET console, Blazor Server, Blazor WebAssembly, Unity) connects to the debugger over WebSocket and sends the statements it ran and variable values
  - The debugger observes without stopping and sends the debuggee **WaitPoints** (make the debuggee's thread wait at a statement), **Tracepoints** and **Watch Expressions** (expressions evaluated inside the debuggee)
- The debugger is one ASP.NET Core (.NET 10) process (`src/Hosts/App`) with three ports
  - **The UI port** (default `localhost:5710`): the Blazor Server screen (SignalR at `/_blazor`) and a `POST` endpoint that receives browser logs (`BrowserConsoleLog`). Responses carry a CSP
    - The Host header name must be localhost-like or the name of an `--allowed-origin` (the origin a relay shows in the browser). An Origin, if present, must be the UI's own page (localhost-like, the UI port) or exactly an `--allowed-origin` (scheme, name and port)
    - It requires the same Access Token as the Control API, as a cookie (HttpOnly, `SameSite=Strict`) moved from `?token=` in the opening URL (`UiPortAccessPolicy`)
  - **The debuggee port** (default `ws://localhost:5700/ws`): debuggees connect, register their process and projects (including the absolute path of the instrumentation **Map**) and send execution records; they receive settings and resume instructions
    - It listens on loopback by default, and also on the addresses given to `--accept-remote-debuggees <address>` (never on all interfaces). An Origin, if present, must be localhost-like; Host is localhost-like by default (`ObservationPortAccessPolicy`). Up to 16 MB per message
    - Blazor WebAssembly debuggees connect **from inside the browser** (the Origin is that debuggee's site)
  - **The Control API** (`http://localhost:5700/api`): HTTP. AI agents (following the skill file `.rtd/SKILL.md` the debugger writes) place WaitPoints, Tracepoints and Watch Expressions with curl, read records and snapshots, and stop the debugger with `/api/shutdown`
    - A request passes only when the client is loopback, the Host is localhost-like, there is no Origin header, and the Access Token matches (`ObservationPortAccessPolicy`). The token changes at every start and is read from a file under the owner's profile (`Authorization: Bearer`)
- Records and settings are written to `.rtd/` on disk (settings, sessions, flight-recorder recordings, build snapshots = copies of the Map and the sources). The screen reads source files to draw them
- The defenses, the accepted risks and the known gaps are in `docs/ja/security/threat-model.md`
- **Planned**: a relay app will pass the UI port through its gatekeeper (passkey login) so the debugger screen can be viewed from a phone (over Tailscale). Please also look at what can reach the entry points from outside once relayed

## Entry points assumed (where things can come from)

(The source of truth for assumptions, the diagram and reach levels is `docs/ja/security/threat-model.md`. In the next review, replace this section with the symbols and paths of threat-model.md's diagram.)

1. **Other sites opened in the PC's browser**: they reach the three localhost ports through the browser (are there defenses against CSRF, cross-site WebSocket and DNS rebinding?).
   Is it protected against connecting as a fake debuggee to show fake values, making the debugger read or write something, stopping a debuggee with a WaitPoint, stopping the debugger, and so on?
2. **Data the debuggee handles** (debuggee variables, strings, type names, exception messages): when they reach the screen as values, are they drawn as text, not HTML?
3. **Registering debuggees** (what entry point 1 connected from a browser; with `--accept-remote-debuggees <address>`, devices that reach that address, such as devices on the tailnet): are the Map path, project key, relative source paths and numbers in messages limited to the places and ranges the owner intends?
   Can they reach reading or writing any file on the PC, writing outside `.rtd`, or crashing the debugger?
4. **Repository contents** (sources of instrumented projects, Maps, `.rtd` settings, flight-recorder recordings; written by AI or others): when read and drawn, is nothing read outside the root? (Expressions in `.rtd` settings run inside the debuggee; accepted.)
5. **Devices on the same LAN or tailnet**: is anything listening on 0.0.0.0?
6. **An AI agent fooled by prompt injection** (Claude Code and the like): it can call the Control API with curl from the same PC. Can it open a port to the outside through "an easy path that looks like a legitimate feature"?

Accepted, no need to report: **local processes running as the same Windows user can operate the debugger** (no OS boundary; they can read the Access Token file).
Watch Expression and Inspect expressions are not validated or sandboxed and can call any method of the debuggee (`docs/ja/reference/observation.md`). However, if expressions or WaitPoints can be placed **from elsewhere (entry points 1, 3, 5)**, do report that.

## Places to look at especially

- `src/Observation/Infrastructure/Messaging/` (listening and middleware order in `KestrelWebSocketServer.cs`, `WebSocketMessageRouter.cs`)
- `src/Observation/Infrastructure/Messaging/ObservationPortAccessPolicy.cs` (checks on the observation port) and `src/Observation/Infrastructure/ControlApi/ControlApiEndpointHandler.cs` (side effects of GET, how bodies are received, Content-Type)
- `src/Hosts/App/DebuggerApp.cs`, `DebuggerCommandLine.cs`, `Services/BrowserConsoleLog.cs`, `Services/FileSystemSourceFileReader.cs`, `wwwroot/client-log.js`
- `src/Observation/Application/Registration/` (values received at debuggee registration: the gzip Instrumentation Map and how far it expands), `src/Observation/Infrastructure/Session/PhysicalBuildSnapshotFileStore.cs` (extracting the source snapshot zip that the debuggee sends)
- `src/Observation/Application/Session/` (path construction in `BuildSnapshotStore.cs`, `SessionFileLayout.cs`, `ProjectStableKeyContract.cs`), `src/Observation/Application/Recording/` (paths from recording ids)
- `src/UI/` (how values, names and sources are drawn: `MarkupString`, JS interop, `Projections/SourceLocationProjection.cs`)
- `src/Protocol/` (message shapes, decoding) and `src/Instrumentation/Infrastructure/Messaging/` (what the debuggee receives from the debugger)

## Checklists

For each checklist item, check whether the defense exists or falls short. The tables are appended at the end (L and C).

## Report format (write the report in Japanese)

First give a table of all findings (severity, location, one-line summary), then the details of each finding (so the list survives if the output is cut off).

For each finding:

- **Severity**: high (from another site or the LAN, can reach stopping the debuggee, reading values, reading or writing files on the PC, or running commands) / medium / low
- **Checklist item**: the ID in the appended tables ("none" if none applies)
- **Location**: `file:line`
- **Missing defense**: from which entry point, which value or call reaches what, and what is not protected (where in the code it is not checked)
- **Confidence**: certain (holds on the code) / to be checked (depends on the environment or library behavior)
- **Proposed fix** (without breaking the legitimate callers: native debuggees, Blazor WebAssembly debuggees, UiProbe, the curl of AI agents that follow `.rtd/SKILL.md`)

Do not write generalities ("input should be validated") or the accepted items above. For checklist items you looked at and found fine, list the IDs briefly as "looked at, no problem".
