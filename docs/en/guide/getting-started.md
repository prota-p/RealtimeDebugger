<!-- translation-of: docs/ja/guide/getting-started.md @ 6ecc020a4a91aaa6f01681cbb0da359aab991499 -->

# Getting started with RealtimeDebugger

This guide walks you through the main features of RealtimeDebugger in about 10 minutes. It does not cover every operation.

To start the debugger and run the program you want to examine (the **debuggee**) with instrumentation, see [Getting started](../../../README.md#getting-started) in the README. This guide starts with the debuggee running and the debugger's screen open.

For what RealtimeDebugger cannot do and the conditions for each environment, see [Environments and constraints](environments.md).

## How to read the debugger's screen

The screen is divided into several sections (**panes**). The red numbers in the figure correspond to the numbers in the table below.

![The whole screen of the debugger, with numbers on the eight panes](../../images/getting-started/overview.png)

| No. | Pane | What you see |
|---|---|---|
| 1 | Explorer (upper left) | The running debuggee and its projects and files |
| 2 | Methods (lower left) | The methods in the open file |
| 3 | Code (center) | The source code. The debugger colors the statements that ran. |
| 4 | Values (right) | The values recorded at the statement you selected |
| 5 | Screen (below Values on the right) | Screenshots of the debuggee (if you set up capture) |
| 6 | Timeline (top) | When the debuggee ran and how much code it ran over time |
| 7 | Observation Sets (bottom left) | A list of the entries in your observation configuration |
| 8 | Trace Log (bottom right) | A list of the recorded Trace Events |

Each execution of the debuggee is a **run**. When you restart the debuggee, the display switches to the new run. To select an earlier run, expand the top row in Explorer.

## 1. See which code ran

Select a file in the Explorer pane to see its source code in the Code pane. You can also press `Ctrl+P` to search by file or method name.

Try using the debuggee. The debugger colors the statements that just ran, and the color fades over time. This coloring is the **Heatmap**. The bars next to the entries in Explorer and in the Methods pane also show which code ran.

You can always see which code ran, with no setup in advance.

## 2. Record values at a statement

Right-click a statement you want to examine and choose `Add tracepoint`. This adds a **Tracepoint**, an observation point where the debuggee records the values of variables each time it runs the statement. You do not need to restart or rebuild the debuggee.

Click a statement to select it. The Values pane shows the values of the variables in scope at that statement (`Locals`), and the values update each time the debuggee runs the statement.

You can record the values of expressions as well as variables. Right-click a statement, choose `Watch…`, type an expression (for example, `player.Position.X`), and press Enter. An expression that you record is a **Watch Expression**.

![The screen with a Tracepoint placed](../../images/getting-started/tracepoint.png)

The figure shows the screen with a Tracepoint on the statement on line 15 and two expressions being recorded. A statement with a Tracepoint has an icon to the left of its line (1). The latest values of the expressions appear to the right of the line of code (2) and in Values (3). The recorded events are listed in the Trace Log pane (4).

Trace Log shows the recorded Trace Events. It groups them by the method call in which they occurred and nests each call under its caller. Inside a loop, it also groups events by Loop Iteration. The position of a value in the list tells you which call and which iteration it belongs to.

Trace Log groups events only for methods where you place a Tracepoint or a WaitPoint (see [4. Slow down or hold a thread](#4-slow-down-or-hold-a-thread)). Grouping starts with calls that begin after you place it. If the method is already running when you place it, grouping starts the next time the method is called (for an async method or an iterator, the next time it resumes). Until then, events appear outside the groups. The iteration count also starts only when grouping starts.

To see the events in a single list in the order they occurred, click `Time` at the upper left of Trace Log. Click `Tree` to return to the nested view.

Click the time or a value in a row to see the values at that time in Values. Click `Latest` on the toolbar to return to the latest state.

## 3. Read values with Inspect

If a recorded value is an object, expand it in the Values pane to see the `Read members now` row. When you expand this row, the debugger reads the current values of the object's members from the running debuggee. This operation is **Inspect**.

Values shows two kinds of values side by side, taken at different points in time.

| Value | When the debuggee had that value |
|---|---|
| Recorded value (Tracepoint and Watch Expression) | The moment execution reached the statement |
| Value read with Inspect | The moment you expanded the `Read members now` row |

Inspect shows the value at the time you expand the row. If the debuggee has continued to run since execution reached the statement, the value may have changed. This also applies when you use the Timeline pane to look at an earlier point in time. The debugger reads the current value from the object that the debuggee had the last time execution reached that statement, which may be a different object from the one in the hit you are viewing.

To keep the value as it was when execution reached the statement, right-click the row for the member you read and choose `Add to watch`. The debuggee starts recording that value the next time it runs the statement.

## 4. Slow down or hold a thread

Right-click a statement and choose `Add waitpoint`. This adds a **WaitPoint**, a setting that makes any thread that reaches the statement wait. At first, the thread waits 500 milliseconds each time, and you can change the wait time in the pop-up that appears.

- Enter a number of milliseconds and press Enter to make the thread wait that long each time it reaches the statement. This lets you slow down code that runs too fast to follow.
- Click `∞` to hold the thread until you remove the WaitPoint. A pause icon appears at the statement where the thread is held. When you remove the WaitPoint, the thread resumes.

![The screen with a thread held at a WaitPoint](../../images/getting-started/waitpoint.png)

The figure shows the screen with a thread held at the statement on line 17. A pause icon appears at that statement (1), and the number of held threads appears in the status bar at the bottom of the screen (2).

Only the thread that reached the statement stops. Other threads keep running, and you can continue to observe the debuggee on the screen. While the thread is held, you can still see the values in the Values pane and use Inspect.

## 5. Go back in time and save a record

RealtimeDebugger always keeps a record of the last few minutes, so you can go back in time immediately.

Click a point in the Timeline pane to go back to that time and see the Heatmap and the values recorded then. The debuggee does not stop; it keeps running. Click `Latest` on the toolbar to return to the latest state.

You can go back only a few minutes, and the debugger discards the oldest data first. After the debuggee exits, you can no longer go back. To keep the record, click `Freeze` on the toolbar before then. The debugger saves the recent record to a file. This operation is **Freeze**, and the saved record is a **Recording**.

Click `Recording` on the toolbar to see the list of Recordings. You can open a Recording even after the debuggee exits and use Timeline to go back in time in the same way. Click `LIVE` to return to the running debuggee.

## 6. Examine the same record with an AI agent

An AI agent can read the same record that you see, and it can also set up the observation configuration. The first file the AI agent reads is `.rtd/SKILL.md`, the skill file that the debugger writes to the `.rtd/` folder in your repository. It explains how to use the API to set up the observation configuration and how to read the files. If you add a line to your AI instructions file that tells the agent to read it, you do not need to name the file in every request (see [Let an AI agent use RealtimeDebugger](setup.md#let-an-ai-agent-use-realtimedebugger)).

To have the AI agent read the record and explain what happened, ask it something like this:

```
Read .rtd/SKILL.md and look at the execution record in .rtd/session/ and the code.
Explain why this code behaves the way it does.
```

To have the AI agent set up the observation configuration, ask it something like this. The Tracepoints and Watch Expressions that the AI agent adds appear on the screen just like the ones you add.

```
Read .rtd/SKILL.md and place a Tracepoint where the code calculates the order total.
Use Watch Expressions to record the total and the number of line items. Once you have the values, explain how they change over time.
```

## More RealtimeDebugger features

The tables below list features that this guide has not covered yet. Many of these operations are in the menu that opens when you right-click an item.

### What you can do with the observation configuration

| Feature | How to use it |
|---|---|
| Observation Set | You can name groups of settings and switch between them. In Observation Sets, click `+` to create a set and `▾` in the header to switch sets. Only the set you select takes effect. |
| Notes | Right-click a statement and choose `Add note…` to write a note for that statement. You can also add a note to a set. |
| Turn off recording temporarily | Right-click the Tracepoint icon and choose `Turn off`. The expressions stay in place. If you choose `Skip locals`, the debuggee records only the values of the expressions. |
| How much of a value to record | Right-click an expression and choose `Extent…` to set how many sequence elements, levels of members, and characters to record |
| Capture the debuggee's screen | Right-click a project in Explorer, choose `Add screenshot…`, and select the window to capture. The screenshots appear in the Screen pane. When you go back in Timeline, Screen shows the image from that time. |

### Ways to view and copy values

| Feature | How to use it |
|---|---|
| Values next to the code | Code also shows the latest value of each Watch Expression to the right of the line. To hide these values, open `⋯` in Code and turn off `Inline values`. |
| Type an expression to read its value | Type an expression in the Inspect field in Values. The debugger reads its value from the running debuggee. |
| Read part of a sequence | Right-click a sequence value in Values and choose `Inspect last 10 elements` (the last 10 elements) or `Inspect count` (the number of elements) |
| Long strings | Right-click a string value and choose `View text…` to read the full text |
| Copy | The right-click menu has `Copy value` (the value), `Copy row` (the Trace Log row), and `Copy location` (the file and line) |

### Filter Trace Log and choose columns

| Feature | How to use it |
|---|---|
| Filter | Use `OBSERVATION SET` in the header bar to show only statements in the Current Observation Set. Use `PLACE` to show only the selected project, file, method, or statement. You can also right-click a statement or file and choose `Filter Trace Log here`. |
| Expand values | Click `›` in a row to see all the values recorded for that Trace Event |
| Choose columns | Right-click a column header to add columns such as the thread number and tick number. Drag the divider between headers to change the width of Place. |

### Check how much is recorded and the limits

There are limits on how much the observation points can record. The status bar at the bottom of the screen shows how much room is left.

| Item | Meaning and what to do |
|---|---|
| `usage` | How much of the limit is in use now, as a percentage. Anything over 100% is not recorded. Click it to see the breakdown, which shows the Tracepoints that record the most. |
| `loss` | The number of events that could not be recorded. When it is not 0, the record is incomplete in that range. The Timeline pane also shows the range. |
| `back` | Appears only while the recorded values have reached the memory limit and you can go back less far. It shows how far back you can go now. |

When `usage` is high or `loss` grows, remove Tracepoints from lines that run very often (such as lines that run every frame), or record fewer values. For the limit of each item, see [量と上限](../../ja/reference/observation-usage.md#量と上限) (in Japanese).

### Arrange the panes and stop the debugger

| Feature | How to use it |
|---|---|
| Pane Arrangement | Use `Panes` on the toolbar to switch between the arrangement with the code in the center (`Code`) and the one with Trace Log in the center (`Trace`) |
| Pane size | Drag a divider to resize a pane. Use the buttons on the right of the header to maximize or collapse a pane. |
| Number of held threads | When a WaitPoint holds threads, an icon for held threads appears in the status bar at the bottom of the screen and at the corresponding location in Explorer |
| Stop the debugger | The debugger keeps running when you close the browser tab. To stop it, open `⋯` at the right end of the toolbar and choose `Stop debugger…`. |

## Troubleshoot instrumentation and missing colors

| What happens | What to check |
|---|---|
| No colors appear when you run the debuggee | Look for a line containing `is instrumented` in the build output. If you see `is not instrumented`, the reason follows it. Also check that you added the package to the project and that you are using a Debug build. |
| A statement no longer shows a color after you edit the code | The debugger cannot observe methods you change with Hot Reload until you rebuild. Rebuild and restart the debuggee. |
| You want to turn off instrumentation | Set `RtdbAuto` to `false` in `.rtd/instrument.props` |

For other conditions, see [Which builds are instrumented](environments.md#which-builds-are-instrumented).
