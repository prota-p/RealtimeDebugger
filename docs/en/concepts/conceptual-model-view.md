<!-- translation-of: docs/ja/concepts/conceptual-model-view.md @ 6d6b7ed62f29cf1fd50657b3efdc647247a2736d -->

# Conceptual model: Viewpoint, Focus and Projection

This document defines Viewpoint, Focus, and Projection, and specifies what the debugger shows in each Pane based on Execution Facts and intent. [conceptual-model.md](conceptual-model.md) defines execution, intent, and Execution Facts. This document uses the notation and symbols defined in [0. Notation and symbols in the conceptual model](conceptual-model.md#0-notation-and-symbols-in-the-conceptual-model).

---

## 6. Viewpoint and Focus

A **Viewpoint** $u$ is the unit in which the user views Execution Facts. Each browser tab with the debugger UI open corresponds to one Viewpoint. $\mathit{Viewpoint}$ is the set of Viewpoints.

Viewpoints do not correspond one-to-one with users. Whether one user opens three tabs or three users open one tab each, there are three Viewpoints.

All Viewpoints share the same Execution Facts and intent. Only the Pane Arrangement and Focus differ from one Viewpoint to another.

$$
u = (\mathit{PaneArrangement}_u,\ \mathit{Focus}_u)
$$

- $\mathit{PaneArrangement}_u$ represents the Panes in Viewpoint $u$ and their arrangement as a tree that shows the hierarchy of frames. For each Viewpoint, the user chooses one of two built-in arrangements: one centered on code or one centered on traces.
- $\mathit{Focus}_u$ is the **Focus** that represents what the user is looking at in Viewpoint $u$. This document omits the subscript $u$ when the context identifies a single Viewpoint.

An AI agent has neither a Viewpoint nor a Focus. Each time it calls the Control API, it specifies the run, statement, and tick as arguments.

The debugger does not support a workspace that arranges multiple Viewpoints together on the screen (not implemented: [B282](../../ja/development/backlog.tsv)). It also cannot synchronize parts of Focus, such as the run or tick, across Viewpoints (not implemented: [B170](../../ja/development/backlog.tsv)).

Focus is a tuple of the following five components.

$$
\mathit{Focus} = (\mathit{source}, \mathit{run}, \mathit{place}, \mathit{occurrence}, \mathit{tick})
$$

| Component | Meaning |
|---|---|
| $\mathit{source}$ | The source of Execution Facts (LIVE or a specific Recording) |
| $\mathit{run}$ | The run the user is viewing |
| $\mathit{place}$ | The location in the code: the deepest selected Scope Node $n$ or statement $s$ in the hierarchy, or $\bot$ if the user has selected neither |
| $\mathit{occurrence}$ | The position in the Execution Tree: one Execution Node in Focus, one hit in Focus, or $\bot$ for no selection |
| $\mathit{tick}$ | The position on the time axis: Latest follows the latest tick, and Pinned specifies one tick within the range the source retains |

$\mathit{source}$ specifies only which record the user is viewing. For both LIVE and Recording, the user can choose Latest or Pinned as the position on the time axis.

$\mathit{occurrence}$ identifies which single execution of the code at $\mathit{place}$ the user is looking at. The debugger identifies the hit in Focus by its event sequence number. The hit in Focus belongs to the tick that $\mathit{tick}$ specifies, and $\mathit{occurrence}$ itself has no timestamp.

Projections use the following notation for the Execution Facts and positions that correspond to the components of Focus.

- $\mathit{ExecutionFacts}_{\mathit{source}}$ denotes the Execution Facts from $\mathit{source}$.
- $\mathrm{now}(\mathit{Focus})$ denotes the tick the debugger uses for the Projection. For Pinned, it is the specified tick. For Latest, it is the latest tick in the source.
- $\mathrm{within}(\mathit{place})$ denotes the set of statements at the selected location. If $\mathit{place}$ is a statement $s$, the set is $\lbrace s \rbrace$. If it is a Scope Node $n$, the set is $\mathrm{under}(n)$. If it is $\bot$, the set contains all statements in the run.
- $\mathrm{code}(x)$ denotes the location in the code that corresponds to an Execution Node or hit. If $x$ is a hit or an Execution Node for a Loop Iteration, the location is the corresponding statement. If $x$ is an Execution Node for a method, the location is that method.

The following constraints apply to the positions in Focus.

- If $\mathit{occurrence} \neq \bot$, the location in the code satisfies $\mathit{place} = \mathrm{code}(\mathit{occurrence})$
- If $\mathit{occurrence}$ is a hit, the debugger pins $\mathit{tick}$ to the tick in which the hit occurred

When the user changes one position, the debugger updates the other positions to satisfy these constraints. For example, when the user selects a different location in the code, the debugger clears the selection for $\mathit{occurrence}$. For the update rules for each operation, see [関心（FocusState）と連動規約](../../ja/reference/ui/overview.md#関心focusstateと連動規約) (in Japanese).

Projects, files, methods, and statements form a containment tree. Each statement has exactly one parent, so a single component can represent the location in the code. The debugger keeps the selections in `FocusState` in order from project to file to method to statement. When the user makes a new selection at a higher level, the debugger clears the selections at lower levels.

The debugger keeps $\mathit{place}$ independent of $\mathit{run}$. When it switches $\mathit{run}$ or $\mathit{source}$, it leaves $\mathit{place}$ unchanged and locates the corresponding place in the destination run.

In addition to the build-specific identifiers, the debugger keeps the project key and the relative path of the file. It can therefore identify the same location, down to the file level, even in a run that uses a different build. For how the debugger identifies the location, see [場所の特定](../../ja/reference/ui/focus-place.md#場所の特定) (in Japanese).

The following table shows an example in which one user views different files in the same run from two Viewpoints. The user views the same Execution Facts with a different Focus in each Viewpoint.

| Viewpoint | $\mathit{source}$ | $\mathit{place}$ | Scopes that contain the selected location | $\mathit{tick}$ |
|---|---|---|---|---|
| Left | LIVE | The statement `History.Add(result);` in `Calculator.cs` | `Remember`, its file, and its project | Latest |
| Right | LIVE | `LoopStatus.cs` (only the file is selected) | The file and its project | Pinned (tick 120) |

---

## 7. Projection of Execution Facts onto Panes

A **Projection** is a function that determines what the debugger shows in Pane $i$ of Viewpoint $u$.

$$
\text{Pane}_i = \mathit{Projection}_i(\mathit{ExecutionFacts}_{\mathit{source}},\ \mathit{ObservationConfiguration},\ \mathit{Binding},\ \mathit{Focus}_u)
$$

As defined in [Section 3](conceptual-model.md#3-intent-and-observation-configuration), $\mathit{Binding}$ is a value the debugger derives from $\mathit{ObservationConfiguration}$ and the build. A Projection therefore has three independent inputs: Execution Facts, intent, and Focus. $\mathit{Projection}_i$ is a pure function: it always returns the same display content for the same inputs. In Viewpoint $u$, the debugger shows only the Panes in $\mathit{PaneArrangement}_u$.

Through the UI, the user can change only $\mathit{Focus}$ or $\mathit{ObservationConfiguration}$. Only the debuggee and the debugger, which captures the screen from outside the debuggee, produce Execution Facts.

### 7.1 Projection for each Pane

The following table shows the range of code and time each Pane covers and what it displays. The Pane names match the headings on the screen (`IUiText.PaneTitle`). For the Pane Arrangement, see [全体レイアウト](../../ja/reference/ui/overview.md#全体レイアウト) (in Japanese).

In the table, $t$ denotes $\mathrm{now}(\mathit{Focus})$, and $\mathit{place}$ denotes the $\mathit{place}$ component of $\mathit{Focus}$.

| Pane | Code range (space) | Time range | What the Pane shows |
|---|---|---|---|
| Explorer, Methods | Each Scope Node | tick $t$ | $\mathrm{heat}(n, t)$ for each Scope Node $n$ |
| Code | Each statement in the file that corresponds to $\mathit{place}$ | tick $t$ | $\mathrm{heat}(s, t)$ and the values from the last hit at or before tick $t$ for each statement, icons for $\mathit{ObservationConfiguration}$ and $\mathit{Binding}$, and $\mathrm{held}(t)$ |
| Timeline (upper track) | All statements in the run ($\mathrm{within}(\bot)$) | A range of ticks | For each column, the maximum of $\lvert \mathit{Activity}(t) \rvert$, the number of statements the debuggee executed per tick, over the ticks in that column |
| Timeline (lower track) | $\mathrm{within}(\mathit{place})$ if $\mathit{place} \neq \bot$ | A range of ticks | Whether $\mathrm{within}(\mathit{place}) \cap \mathit{Activity}(t) \neq \emptyset$ holds for each tick, and the interval spanned by the events under the selected Execution Node |
| Timeline (markers) | All statements in the run ($\mathrm{within}(\bot)$) | A range of ticks | Markers for the start and end of $\mathit{WaitEvents}$ |
| Timeline (`Plugin Track`) | — | A range of ticks | Thumbnails of $\mathit{Frame}$ |
| Trace Log | Statements filtered by the $\mathit{place}$ hierarchy and by whether they have a row in the Current Observation Set (all statements in the run by default) | A range of ticks | $\mathit{TraceHits}$ and $\mathit{WaitEvents}$ in the $\mathit{Nodes}$ hierarchy (the user can also switch to chronological order) |
| Values | Statement $s$, if $\mathit{place}$ is a statement $s$ | tick $t$ | The values from the last hit at statement $s$ at or before tick $t$, or the values from the hit in Focus |
| Observation Sets | — | — | A list of $\mathit{ObservationConfiguration}$ and $\mathit{Binding}$ |
| Screen | — | tick $t$ | $\mathit{Frame}(t)$ |

The debugger changes the display according to the selected position as follows.

- **Timeline**: If $\mathit{place}$ is $\bot$, the debugger leaves the lower track empty because it would cover the same statements as the upper track. If $\mathit{occurrence}$ is an Execution Node, the debugger shows the interval spanned by the events under that Execution Node on the lower track.
- **Trace Log**: The debugger filters by the $\mathit{place}$ hierarchy down to the depth the Pane retains. It shows the row that corresponds to $\mathit{occurrence}$ as selected.
- **Values**: If $\mathit{occurrence}$ is a hit, the debugger shows the values from that hit. It shows Inspect results in a separate area.

Execution Facts lie along two axes, space and time, and each Pane shows the range given in the preceding table. The debugger aggregates them only by level in the tree and by tick.
