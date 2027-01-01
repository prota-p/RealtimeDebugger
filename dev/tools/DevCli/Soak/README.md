# soak — the debugger under load over time

`dotnet dev.cs soak` is a subcommand of the development entry point ([DevCli](../README.md)).

Checks that the debugger does not degrade as time passes and the records fill their limits. A problem of this kind appears only after minutes, so no ordinary test finds it; run this before a release and after a change to how a pane follows new records.

```bash
dotnet dev.cs soak                                # 15 minutes, a sample every 60 seconds, Trace Log in tree order
dotnet dev.cs soak --minutes 60 --order time      # longer, with the Trace Log in time order
```

- Starts the debugger with the load sample and a headless browser (the same start as `debugger --headless --debuggee load` of [DevCli](../README.md)「debugger」), makes the observation set `soak` with a recording row on every statement of the sample (only an expression, so that the limit holds as many trace events as possible), and focuses one of the statements
- Each sample watches the UI for 15 seconds: the DOM updates a second, the tick lag (how old the tick in the status bar is when it changes; median and 95th percentile), and the CPU and working set of the debugger, with the retained trace memory and seconds. The samples are printed and written to `artifacts/soak/soak-<time>-<order>.tsv`
- Fails (exit code 1) when a sample shows fewer than 5 DOM updates a second or a median tick lag over 1 second, or when the working set of the last quarter of the samples is over 1.2 times that of the quarter before it (it may grow while the records fill, and must level off after that)
- Also fails when a pane has failed to render (the pane shows its failure notice and stops updating, while the other panes keep the numbers above healthy); the exception is in `artifacts/run-debugger/debugger.log`
- With the sample's load the trace memory reaches its limit after about 2 minutes, so a run shorter than about 5 minutes checks little
- At the end, also when stopped with Ctrl+C, it removes the set `soak` and puts the current set back. It does not run while a debugger started by `debugger` is up (that one is stopped first, as `debugger` does)
- CI does not run it (it takes minutes and needs a browser)
