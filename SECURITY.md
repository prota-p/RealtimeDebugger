# Security Policy

RealtimeDebugger is in alpha. Only the latest published version receives fixes.

## Reporting a vulnerability

**Do not open a public issue for a vulnerability.**

Use the private reporting form of this repository: open the **Security** tab and press **Report a vulnerability**. The report is visible only to you and the maintainer, and the conversation continues on that page. A GitHub account is required. No email address is published.

Please include:

- The version (package version or commit) and the environment (OS, .NET version, Unity version if any)
- What an attacker can do, and from where (another process on the same machine, another machine on the network, a file the debugger reads, a web page open in the same browser)
- Steps or code that reproduce it

You will get a first reply on the report page. This is a project maintained by one person, so the reply can take several days. The reply says which of these the report leads to:

- **Not a vulnerability**: you get the reason in a reply, and the conversation is closed. Nothing is published.
- **A known and accepted risk**: you get the reason in a reply. If you pointed out something the threat model did not consider, the threat model is updated.
- **A vulnerability**: it is fixed, and when the fixed version is released the maintainer publishes a security advisory (a public notice on the Security tab of this repository) that tells users which versions are affected and that they should update. You are thanked by name there unless you prefer not to be.

## What to expect of the tool

RealtimeDebugger observes a running program and writes what it observed (values of variables, source file paths, screenshots) to files under `.rtd/` and serves it to a browser on the same machine. It is a development tool: do not attach it to a program that handles production data.

The threats considered and the risks accepted are written in the threat model ([docs/ja/security/threat-model.md](docs/ja/security/threat-model.md), in Japanese).
