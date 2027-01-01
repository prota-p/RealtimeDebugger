<!-- translation-of: docs/ja/concepts/conceptual-model.md @ 312464ac73bb0be2d88dcbbf620c7dd7c17f3011 -->

# Conceptual model

RealtimeDebugger records only part of the debuggee's execution as Execution Facts. It always records whether the debuggee executes each statement, but it records details such as variable values only for the statements that users and AI agents specify in the observation configuration. It does not record the entire state of the debuggee as it runs. The debugger displays Execution Facts in each Pane according to the Focus of each Viewpoint.

This document uses sets and functions to define the relationships among execution, intent, and Execution Facts. **Intent** is what a user or an AI agent wants to observe.

```
Execution --(map only the part that matches the intent)--> Execution Facts --(select by the Focus of each Viewpoint)--> Projection (Pane)
```

Two documents define the conceptual model: one covers observation, and the other covers presentation.

| Document | What it defines | Sections |
|---|---|---|
| This document | What RealtimeDebugger observes and records (space and time, execution, intent, Execution Facts) | 0–5 |
| [conceptual-model-view.md](conceptual-model-view.md) | How the debugger displays Execution Facts (Viewpoint, Focus, Projection) | 6–7 |

This model assumes that the debugger receives Execution Facts without loss. For how the debugger handles loss, see [記録の保証: 欠損した範囲は必ず記録する](../../ja/reference/recording.md#記録の保証-欠損した範囲は必ず記録する) (in Japanese).

---

## 0. Notation and symbols in the conceptual model

| Notation | Meaning |
|---|---|
| $\langle a_1, a_2, \dots \rangle$ | An ordered sequence |
| $2^{X}$ | The set of all subsets of $X$ (the power set) |
| $f : X \to Y$ | A function that maps each element of $X$ to exactly one element of $Y$ |
| $f : X \rightharpoonup Y$ | A partial function that defines a value for only some elements of $X$ (equivalent to $f : X \to Y \cup \lbrace \bot \rbrace$) |
| $\bot$ | No value |
| $h.s$ | Component $s$ of tuple $h$ |
| $\mathit{Statement}$, $\mathrm{under}$, $\mathit{tick}$ | Italic names that start with a capital letter denote sets or functions that correspond to glossary terms. Upright names denote functions derived from them. Lowercase italic names denote tuple components. |

For example, $f : Y \to 2^{X}$ maps each element of $Y$ to exactly one subset of $X$. This document uses $\rightharpoonup$ for functions and $\bot$ for tuple components to indicate that a value may be absent.

The following table maps the symbols for sets and functions to the terms in [ubiquitous-language.md](../../ja/concepts/ubiquitous-language.md) that they are named after.

| Symbol | Glossary term | Meaning | Letter for an element | Section |
|---|---|---|---|---|
| $\mathit{Statement}$ | `Statement` | The set of statements | $s$ | 1 |
| $\mathit{ScopeNode}$ | `Scope Node` | The set of projects, files, and methods | $n$ | 1 |
| $\mathit{Tick}$ | `Tick` | The set of tick numbers | $t$ | 1 |
| $\mathit{Thread}$ | — | The set of threads | $\theta$ | 1 |
| $\mathit{Execution}$ | `Execution` | An execution (a sequence of events) | $e$ | 2 |
| $\mathit{ObservationConfiguration}$ | `Observation Configuration` | The observation configuration that expresses intent (a collection of Observation Sets, the Current Observation Set, and a `Screenshot` setting per project) | — | 3 |
| $\mathit{ObservationSet}$, $\mathit{row}$ | `Observation Set`, `Observation Set Row` | A named group of observation settings and a row in that group that specifies the settings for one statement | — | 3 |
| $\mathit{Tracepoint}$, $\mathit{WatchExpression}$, $\mathit{WaitPoint}$, $\mathit{Screenshot}$ | The terms with the same names as the symbols | The active observation configuration, which the debugger derives from the rows of the Current Observation Set and the `Screenshot` settings that apply regardless of the set | — | 3 |
| $\mathit{Binding}$ | `Binding Report` | The result of checking whether the debugger can bind each row of the Current Observation Set to a build | — | 3 |
| $\mathit{ExecutionFacts}$ | `Execution Facts` | Execution Facts (a tuple of 5 components) | — | 4 |
| $\mathit{Activity}$ | `Execution Activity` | The set of statements the debuggee executes in each tick (Layer 1) | — | 4.1 |
| $\mathit{TraceHits}$ | `TraceHit` | A sequence of hits (Layer 2) | $h$ | 4.2 |
| $\mathit{Nodes}$ | `Execution Node` | A sequence of Execution Nodes (Layer 2) | $c$ | 4.2 |
| $\mathit{WaitEvents}$ | `Wait Event` | A sequence of events that occur when threads wait at WaitPoints | $w$ | 4.3 |
| $\mathit{Frame}$ | `Screenshot Frame` | The debuggee's screen as the debugger captures it from outside the debuggee | — | 4.4 |
| $\mathit{Viewpoint}$ | `Viewpoint` | The set of Viewpoints | $u$ | 6 |
| $\mathit{PaneArrangement}$ | `Pane Arrangement` | The Pane Arrangement of a Viewpoint | — | 6 |
| $\mathit{Focus}$ | `Focus` | Focus (one per Viewpoint) | — | 6 |
| $\mathit{Projection}$ | `Projection` | A Projection (a pure function for each Pane) | — | 7 |

---

## 1. Space and time in a run

- A **build** is the output of building a project once with instrumentation enabled. The debugger identifies a build by its `BuildId`.
- A **run** represents one start of the debuggee. The debuggee loads one or more builds in a run.

**Space** represents locations in the code. The mapping between statements and Scope Nodes in the `Instrumentation Map` of each build determines the structure of this space.

$$
\mathit{Statement} = \text{set of statements}, \qquad \mathit{ScopeNode} = \text{set of Scope Nodes}, \qquad \mathrm{under} : \mathit{ScopeNode} \to 2^{\mathit{Statement}}
$$

- A **statement** $s$ corresponds to one sequence point that the compiler generates, which is equivalent to one step when you step through code in Visual Studio. $\mathit{Statement}$ is the set of statements in all the builds the debuggee loads in that run.
- The **tree** represents containment. Its levels, from the top down, are projects, files, methods, and statements. A **Scope Node** $n$ is a project, a file, or a method.
- $\mathrm{under}(n)$ is the set of statements under Scope Node $n$. For example, if `Calculator.cs` contains only statements $s_1, s_2$, then $\mathrm{under}(\texttt{Calculator.cs}) = \lbrace s_1, s_2 \rbrace$.
- $\mathrm{Var}(s)$ is the sequence of variables whose values the debuggee captures at statement $s$, in declaration order. These variables are the `Locals` described in [変数取得の2フェーズ設計](../../ja/reference/observation-values.md#変数取得の2フェーズ設計) (in Japanese).

The unit of **time** is the tick, which each run defines independently. At regular intervals, the debuggee collects observation data in a batch and sends it to the debugger. Each time it collects data, it increments the tick number by 1.

- A **tick** $t$ is the interval from the previous collection to collection number $t$. The numbers start at 1 and have meaning only within the same run. The debuggee assigns a number even to an interval in which it executes no statements.
- The default **collection interval** is 0.1 seconds. The actual interval varies, for example when the debuggee waits for a connection.

$$
\mathit{Tick} = \lbrace 1, 2, 3, \dots \rbrace, \qquad \mathrm{tickOf} : \text{wall-clock time} \to \mathit{Tick}, \qquad \mathrm{at} : \mathit{Tick} \to \text{wall-clock time}
$$

- $\mathrm{tickOf}(\tau)$ is the tick number the debuggee assigns when it first collects observation data after wall-clock time $\tau$
- $\mathrm{at}(t)$ is the wall-clock time at which the debuggee collects observation data for tick $t$, which is the end of the interval
- $\mathit{Thread}$ is the set of threads, and $\theta$ is an element of that set

The following table shows an example in which the debuggee collects observation data about every 0.1 seconds.

| Tick number | Approximate interval |
|---|---|
| 1 | Up to 10:00:00.100 |
| 2 | 10:00:00.100 to 10:00:00.200 |
| 3 | 10:00:00.200 to 10:00:00.300 |

In this example, $\mathrm{tickOf}(\text{10:00:00.250}) = 3$ and $\mathrm{at}(3) \approx \text{10:00:00.300}$.

---

## 2. Execution as a sequence of events

$$
\mathit{Execution} = \langle e_1, e_2, \dots \rangle, \qquad e = (s, \theta, \tau, \sigma)
$$

An execution $\mathit{Execution}$ is a sequence of **events** $e$. Each event means that thread $\theta$ reaches statement $s$ at wall-clock time $\tau$ while the debuggee is in state $\sigma$. $\sigma$ is the entire contents of the debuggee's memory at that instant. RealtimeDebugger records only part of $\mathit{Execution}$ as Execution Facts.

- Because statement $s$ belongs to $\mathit{Statement}$, events do not include the execution of uninstrumented code such as framework code.
- The debuggee sometimes calls a getter or `ToString` to capture a value or to evaluate an expression for Inspect. If a thread reaches a statement inside such a call, RealtimeDebugger does not count it as an event. This behavior is **`Observation Suppression`**.

---

## 3. Intent and observation configuration

Only users and AI agents can change the intent that the observation configuration expresses. The debugger keeps that intent across runs.

A user or an AI agent specifies the value to retrieve with an **expression** that starts from a variable. The expression grammar is a subset of C# that includes comparison and arithmetic operators, operators such as `?.` and `??`, and method calls. RealtimeDebugger does not restrict the code the debuggee runs while evaluating an expression. For the grammar, see [Watch Expression による変数展開](../../ja/reference/observation-values.md#watch-expression-による変数展開) (in Japanese).

```
expression ::= variable | expression.member | expression[expression, …] | (type)expression | new type(expression, …) | literal | (expression)
```

$\mathrm{Expr}(s)$ is the set of expressions that a user or an AI agent can set on statement $s$. Every variable in the expression must belong to $\mathrm{Var}(s)$.

$$
\mathit{ObservationConfiguration} = (\mathit{Sets}, \mathit{current}, \mathit{Screenshots}), \qquad \mathit{Sets} : \text{id} \rightharpoonup \mathit{ObservationSet}, \qquad \mathit{Screenshots} : \text{project} \rightharpoonup \text{Window Selector}
$$

$$
\mathit{ObservationSet} = (\mathit{name}, \mathit{note}, \mathit{rows}), \qquad \mathit{row} = (s, \mathit{trace}, \mathit{wait}, \mathit{note}, \mathit{anchor}), \qquad \mathit{trace} = (\mathit{enabled}, \mathit{exprs})
$$

- An **Observation Set** is a named group of observation settings. Only the Current Observation Set, which $\mathit{current}$ points to, is active. There is always exactly one Current Observation Set. Its initial value is `default`.
- An **Observation Set Row** $\mathit{row}$ specifies the settings for one statement $s$. Each row has a value recording setting, a wait duration, a note, and a Statement Anchor.
  - **Value recording** $\mathit{trace}$ is a pair: $\mathit{enabled}$ indicates whether recording is enabled, and a sequence of expressions specifies the additional values to capture. Each expression belongs to $\mathrm{Expr}(s)$. The debugger keeps the expressions even when value recording is disabled. If the row has no value recording setting, $\mathit{trace}$ is $\bot$.
  - **Wait duration** $\mathit{wait}$ is either a duration in milliseconds or indefinite. If the row has no wait setting, $\mathit{wait}$ is $\bot$. Unlike value recording, a wait setting is either present or absent, with no separate switch to enable or disable it.
  - The **Statement Anchor** $\mathit{anchor}$ describes the statement as it was when the user or AI agent set the row: its file, its method name, its text, and its order of occurrence among statements with the same text. When the build changes, the debugger uses this information to check whether the same number now refers to a different statement.
- The **screen capture settings** $\mathit{Screenshots}$ do not belong to an Observation Set, so they do not change when a user or an AI agent switches the Current Observation Set.

The debugger derives the active observation configuration for each statement from the rows of the Current Observation Set. In the following table, $r(s)$ denotes the row in the Current Observation Set that refers to statement $s$ or to a statement with the same Statement Start as $s$. Statements share a Statement Start if they start at the same position in the same file. If no row matches, $r(s)$ is $\bot$.

| Symbol | Type | How the debugger derives it |
|---|---|---|
| $\mathit{Tracepoint}$ | A subset of $\mathit{Statement}$ | The set of statements $s$ for which $r(s)$ enables value recording $\mathit{trace}$ |
| $\mathit{WatchExpression}$ | $\mathit{Tracepoint} \to$ sequence of expressions | The sequence of expressions in $\mathit{trace}$ of $r(s)$ |
| $\mathit{WaitPoint}$ | $\mathit{Statement} \rightharpoonup$ duration in milliseconds or an indefinite wait | $\mathit{wait}$ of $r(s)$ (independent of $\mathit{trace}$) |
| $\mathit{Screenshot}$ | run $\rightharpoonup$ `Window Selector` | The specified target if all entries in $\mathit{Screenshots}$ for the projects in that run specify the same target and size. If even one differs, there is no value (Invalid). |

The debugger keeps the rows of Observation Sets other than the Current Observation Set as intent but does not apply them. For rows with $\mathit{trace}$ disabled, it also keeps the value recording settings and expressions but does not apply them.

For example, let $s$ be the statement `History.Add(result);` in `Calculator.Remember`. $\mathrm{Var}(s)$ is the sequence `this`, `result`, in that order. If the user sets just one expression, `this.History.Count`, in $\mathit{WatchExpression}(s)$, the debuggee records 3 values each time it reaches statement $s$ (4.2).

For each build, the debugger checks whether it can bind each row of the Current Observation Set to that build. $\mathit{Binding}$ is a function that returns Bound, Unbound, or Invalid for each pair of a row and a build. The debugger derives the result from the intent and the build's `Instrumentation Map`, so the result is neither an Execution Fact nor intent.

| Value | Meaning |
|---|---|
| Bound | The build contains the statement the row refers to, and the debugger can bind the row to that statement |
| Unbound | The build does not contain the statement the row refers to, or the Statement Anchor does not match the statement with that number |
| Invalid | The settings conflict. For example, two rows refer to the same statement or to statements with the same Statement Start. |

When settings conflict, the debugger does not give one row priority over another; it marks all conflicting rows as Invalid.

`Screenshot Coverage` represents the intervals in which the debugger is successfully capturing the screen according to the $\mathit{Screenshot}$ setting. $\mathit{Binding}$ does not include the results of compiling Watch Expressions. The debuggee reports whether compilation succeeds in the `Applied Report`.

---

## 4. Execution Facts

Execution Facts $\mathit{ExecutionFacts}$ are a tuple of the following 5 components.

$$
\mathit{ExecutionFacts} = (\mathit{Activity}, \mathit{TraceHits}, \mathit{Nodes}, \mathit{WaitEvents}, \mathit{Frame})
$$

**4.1 $\mathit{Activity}$: Layer 1**

The debuggee always observes all statements. In Layer 1, the debuggee records only whether it executes each statement in each tick.

$$
\mathit{Activity} : \mathit{Tick} \to 2^{\mathit{Statement}}, \qquad
\mathit{Activity}(t) = \lbrace\, e.s \mid e \in \mathit{Execution},\ \mathrm{tickOf}(e.\tau) = t \,\rbrace
$$

In the example in [Section 1](#1-space-and-time-in-a-run), if the debuggee executes statement $s_7$ at 10:00:00.250 and statement $s_9$ at 10:00:00.280, then $\mathit{Activity}(3) = \lbrace s_7, s_9 \rbrace$. The set stays the same even if the debuggee executes $s_7$ 100 times in that interval.

The debugger uses $\mathit{Activity}$ to find the last tick in which statement or Scope Node $x$ ran and to calculate its Heatmap intensity. The last tick in which a Scope Node ran is the maximum of the last execution ticks of the statements under it.

$$
\mathrm{last}(s, t) = \max \lbrace\, t' \le t \mid s \in \mathit{Activity}(t') \,\rbrace, \qquad \mathrm{last}(n, t) = \max_{s \in \mathrm{under}(n)} \mathrm{last}(s, t)
$$

$$
\mathrm{heat}(x, t) = \mathrm{fade}(t - \mathrm{last}(x, t))
$$

- $\mathrm{last}$ denotes the tick of the last execution. The debugger counts the ticks since that tick (`Age`). If the debuggee has never executed the statement or Scope Node, $\mathrm{last}$ is $\bot$ and $\mathrm{heat}$ is 0.
- $\mathrm{fade}$ is a function that reduces the color intensity (`Intensity`) to 0 as the number of elapsed ticks increases. The debugger UI determines how the intensity decreases.

**4.2 $\mathit{TraceHits}$: Layer 2**

The debuggee records a **hit** each time it reaches a statement, but only if the statement has an active Tracepoint.

$$
\mathit{TraceHits} = \langle h_1, h_2, \dots \rangle, \quad h = (s, \theta, \tau, t, v, \mathit{node}), \qquad \mathit{Nodes} = \langle c_1, c_2, \dots \rangle, \quad c = (\mathit{id}, \mathit{parent}, s, \theta, n)
$$

$$
s \in \mathit{Tracepoint}, \qquad t = \mathrm{tickOf}(\tau), \qquad v = \mathrm{eval}\big(\mathrm{Var}(s) \mathbin{+\!\!+} \mathit{WatchExpression}(s),\ \sigma\big)
$$

- **Hits and values**: Each event in $\mathit{Execution}$ whose statement $s$ belongs to $\mathit{Tracepoint}$ corresponds to one hit $h$.
  - $\mathbin{+\!\!+}$ denotes sequence concatenation. The debuggee evaluates each expression in the sequence in state $\sigma$. $\mathrm{eval}$ returns the sequence of results in the same order.
  - The debuggee first reads the time $\tau$, then captures the variable values and the results of evaluating the Watch Expressions, and finally executes the statement.
  - By default, the debuggee records both variable values and Watch Expression results as summaries at depth 0. A summary contains only the string representation of the value, not the values of its members. The user can omit variable recording for individual rows and specify a Trace Value Extent for each expression. The result of an expression with a specified extent also includes member or element values. A user or an AI agent uses Inspect to read member values later.
- **Method nodes**: Only methods that contain a statement with a $\mathit{Tracepoint}$ or $\mathit{WaitPoint}$ setting have these nodes. Each time thread $\theta$ enters such a method, the debuggee creates one **Execution Node** $c$. Here, $s$ denotes the statement at method entry, and $n = 0$.
  - The Execution Node active on thread $\theta$ at the time of the call determines $\mathit{parent}$. If no node is active, $\mathit{parent}$ is $\bot$.
  - If a statement inside a loop in that node makes the call, $\mathit{parent}$ points to the node for the current iteration of the loop that directly encloses the statement.
  - If a statement outside the loops in that node makes the call, $\mathit{parent}$ points to that node itself.
  - The node of an iterator whose enumeration starts at a loop's head statement is an exception. In this case, $\mathit{parent}$ points to the node for the current iteration of the outer loop. If there is no outer loop, $\mathit{parent}$ points to the calling method's node itself.
- **Loop iteration nodes**: When a hit or a wait occurs in a loop within a node, the debuggee creates a node for that one iteration (`Loop Iteration`). The debuggee also creates a node for the iteration if a method called during that iteration has a node.
  - Here, $s$ denotes the loop's head statement, and $n \ge 1$ is the number of times the thread has reached that statement.
  - $\mathit{parent}$ points to the iteration node of the outer loop. If there is no outer loop, $\mathit{parent}$ points to the method node itself.
- **The node a hit belongs to**: $h.\mathit{node}$ points to the node for the iteration in which hit $h$ occurs in the loop that directly encloses its statement. If the statement is outside any loop, $h.\mathit{node}$ points to the method node. If the statement belongs to no node, $h.\mathit{node}$ is $\bot$.
- **Execution Tree**: The `Execution Tree` is a forest defined by the parent-child relationships that $\mathit{parent}$ represents. It is a tree structure derived from $\mathit{Nodes}$, not part of the Execution Facts themselves.

**4.3 $\mathit{WaitEvents}$: Execution control events**

$\mathit{WaitEvents}$ is the sequence of events that occur when threads wait at WaitPoints.

$$
\mathit{WaitEvents} = \langle w_1, w_2, \dots \rangle, \qquad w = (k, s, \theta, \tau, t, \mathit{node})
$$

- The **kind** $k$ indicates the start or end of a wait. The start event specifies the upper limit on the wait duration. A wait without an upper limit is indefinite.
- The **node where the thread waits** $w.\mathit{node}$ points to the node active on thread $\theta$ at the time of the wait. The same rules apply as for $h.\mathit{node}$ (4.2). The start and end of one wait point to the same node.
- **Held threads**: $\mathrm{held}(t)$ is the set of tuples (`Held`) consisting of a statement, a thread, and a node for each thread that has started waiting by tick $t$ and is still waiting. It includes waits with and without an upper limit. The debuggee sends $\mathrm{held}(t)$ as state, and that state is part of the Execution Facts. The start and end events in $\mathit{WaitEvents}$ mark the times when this state changes.

**4.4 $\mathit{Frame}$: External Observation**

$\mathit{Frame}(t)$ denotes the most recent screen image the debugger captures from outside the debuggee at or before tick $t$.

$$
\mathit{Frame} : \mathit{Tick} \rightharpoonup \text{screen image}, \qquad \mathit{Frame}(t) = \text{most recent image at or before } t
$$

$\mathit{Frame}(t)$ has a value only if tick $t$ falls within a `Screenshot Coverage` interval. The contents of the screen outside those intervals are unknown.

**4.5 Information each component omits**

The following table lists the information that RealtimeDebugger omits from each component of Execution Facts by design. The absence of this information is not a loss of recorded data.

| Component | Information it omits |
|---|---|
| $\mathit{Activity}$ | Execution counts, order of execution within a tick, threads, and state $\sigma$ |
| $\mathit{TraceHits}$ | All information about statements outside $\mathit{Tracepoint}$ and the parts of state $\sigma$ that the expressions do not specify |
| $\mathit{Nodes}$ | Node timestamps and information about the end of a node, calls to methods with neither a $\mathit{Tracepoint}$ nor a $\mathit{WaitPoint}$, iterations that have neither a hit nor a wait and call no method that has a node, and the relationship between the point where one thread hands off work to another and the work that the other thread performs |
| $\mathit{Frame}$ | Screen images outside `Screenshot Coverage` intervals |

---

## 5. Where the debugger stores Execution Facts, and what is not an Execution Fact

- **LIVE** refers to the Execution Facts of a run in progress. The debugger always keeps the $\mathit{ExecutionFacts}$ for the most recent fixed period in the `Flight Recorder`. The latest tick changes each time the debugger receives a new tick.
- A **Recording** is a copy of the records for a range of ticks from $\mathit{ExecutionFacts}$, which the debugger saves to a file. A Recording has the same type as $\mathit{ExecutionFacts}$. Its latest tick is the last tick in the record and does not change.
- **Inspect** is a query that reads a value later through a reference to an object the debuggee captured at the last hit. Inspect results are not Execution Facts, so $\mathit{ExecutionFacts}$ does not include them.

For the definitions of Viewpoint and Focus, see [6. Viewpoint and Focus](conceptual-model-view.md#6-viewpoint-and-focus). For the definition of Projection, see [7. Projection of Execution Facts onto Panes](conceptual-model-view.md#7-projection-of-execution-facts-onto-panes).
