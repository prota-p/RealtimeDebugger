# Contributing

Thank you for trying RealtimeDebugger. It is in alpha, and reports from people who use it on their own programs are what helps most.

## What is welcome

- **Bug reports.** Open an issue with the bug report form. A report needs code that reproduces the problem, the version, and the environment; without them the problem usually cannot be found.
- **Feedback and requests.** What you tried to see and could not, what was hard to read on the screen, which environment you want supported. Open an issue with the feedback form.

Report a vulnerability privately, not in a public issue. [SECURITY.md](SECURITY.md) says how.

## What is not accepted now: pull requests

This repository does not accept pull requests from outside, and the repository setting allows only collaborators to open one. This applies to every kind of change, including small fixes and documentation.

The reason: one person develops this project together with AI agents, and how to run that kind of development well is itself still being worked out. For now, every change is made inside that process, where it is checked by machine against the rules of the project. This policy will be revisited as experience accumulates.

If you found the cause of a bug or have a fix in mind, write it in the issue: the lines you suspect, or a link to your fork or a gist. That is read and used, and you are thanked by name in the commit that uses it.

## How a report is handled

Issues are the entry point only. An accepted report is copied to the backlog of the repository ([docs/ja/development/backlog.tsv](docs/ja/development/backlog.tsv), in Japanese) and worked on from there; the issue is closed with the id of the backlog row or the commit that fixed it.

## Before you attach something

Screenshots of the debugger and files under `.rtd/` contain values from your program. Check that they hold no secrets or personal data before attaching them to a public issue. Code that reproduces the problem in a small program is better than files from your real one.

## Conduct

This project follows the [Contributor Covenant](CODE_OF_CONDUCT.md).

## License

RealtimeDebugger is licensed under the [Apache License 2.0](LICENSE). Text and code you post in an issue for use in the project are taken as offered under the same license (the license itself says so for contributions sent through an issue tracker, in its section 5).
