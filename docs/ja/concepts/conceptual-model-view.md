# 概念モデル: 視点・関心・投影

この文書は、視点、関心、投影を定義し、デバッガが観測事実と意図をもとに各ペインに何を表示するかを定める。実行、意図、観測事実の定義は [conceptual-model.md](conceptual-model.md) に記載する。記法と記号は、同文書の「0. 記法と記号」に従う。

---

## 6. 視点と関心

**視点** $u$ は、利用者が観測事実を参照する単位である。デバッガの UI を開いたブラウザのタブ 1 つが、1 つの視点に対応する。$\mathit{Viewpoint}$ は視点の集合である。

視点と利用者は 1 対 1 には対応しない。利用者 1 人がタブを 3 つ開いた場合も、利用者 3 人がタブを 1 つずつ開いた場合も、視点は 3 つである。

観測事実と意図は、すべての視点で共通である。視点ごとに異なるのは、ペインの配置と関心だけである。

$$
u = (\mathit{PaneArrangement}_u,\ \mathit{Focus}_u)
$$

- $\mathit{PaneArrangement}_u$ は、視点 $u$ に表示するペインとその配置を、枠の階層を示す木構造で表す。利用者は視点ごとに、組み込みの配置からコード中心またはトレース中心のどちらかを選ぶ。
- $\mathit{Focus}_u$ は、視点 $u$ で利用者が何を見ているかを表す**関心**である。この文書では、対象の視点が 1 つに決まる場合、添字 $u$ を省略する。

AI エージェントは、視点も関心も持たない。Control API を呼び出すたびに、引数で run、文、tick を指定する。

デバッガは、複数の視点をまとめて画面に配置するワークスペースには対応していない（未実装: [B282](../development/backlog.tsv)）。また、run や tick など、関心の一部を視点間で同期する機能もない（未実装: [B170](../development/backlog.tsv)）。

関心は、次の 5 つの成分の組である。

$$
\mathit{Focus} = (\mathit{source}, \mathit{run}, \mathit{place}, \mathit{occurrence}, \mathit{tick})
$$

| 成分 | 意味 |
|---|---|
| $\mathit{source}$ | 観測事実の参照先（LIVE または特定の Recording） |
| $\mathit{run}$ | 参照する run |
| $\mathit{place}$ | コード上の位置。選択した階層で最も深い位置にあるノード $n$ または文 $s$、未選択なら $\bot$ |
| $\mathit{occurrence}$ | 実行の木の位置。関心の節 1 つ、関心の hit 1 つ、未選択を表す $\bot$ のいずれか |
| $\mathit{tick}$ | 時間軸上の位置。最新の tick に追従する「最新」または参照先の保持範囲内の 1 つの tick を指定する「固定」 |

$\mathit{source}$ は、どの記録を参照するかだけを指定する。利用者は、LIVE でも Recording でも、時間軸上の位置を「最新」と「固定」から選べる。

$\mathit{occurrence}$ は、$\mathit{place}$ が指すコードのどの 1 回の実行に注目するかを表す。デバッガは、関心の hit を出来事の番号で識別する。関心の hit は $\mathit{tick}$ が指す tick に属し、$\mathit{occurrence}$ 自体は時刻を持たない。

投影では、関心の各成分に対応する観測事実や位置を次の記号で表す。

- $\mathit{ExecutionFacts}_{\mathit{source}}$ は、参照先 $\mathit{source}$ の観測事実を表す。
- $\mathrm{now}(\mathit{Focus})$ は、デバッガが投影に使う tick を表す。「固定」の場合は指定した tick、「最新」の場合は参照先の最新の tick である。
- $\mathrm{within}(\mathit{place})$ は、選択した位置に含まれる文の集合を表す。$\mathit{place}$ が文 $s$ なら $\lbrace s \rbrace$、ノード $n$ なら $\mathrm{under}(n)$、$\bot$ ならその run のすべての文の集合である。
- $\mathrm{code}(x)$ は、節または hit に対応するコード上の位置を表す。$x$ が hit またはループの周の節なら対応する文、メソッドの節ならそのメソッドである。

関心の各位置には、次の制約がある。

- $\mathit{occurrence} \neq \bot$ の場合、コード上の位置は $\mathit{place} = \mathrm{code}(\mathit{occurrence})$ を満たす。
- $\mathit{occurrence}$ が hit の場合、デバッガは $\mathit{tick}$ をその hit が発生した tick に固定する。

利用者が 1 つの位置を変更すると、デバッガはこれらの制約を満たすようにほかの位置を更新する。例えば、利用者がコード上の位置を選び直すと、デバッガは $\mathit{occurrence}$ の選択を解除する。操作ごとの更新規則は、[ui/overview.md](../reference/ui/overview.md)「関心（FocusState）と連動規約」に記載する。

プロジェクト、ファイル、メソッド、文の包含関係は木構造をなし、各文の親は 1 つに決まる。そのため、コード上の位置は 1 つの成分で表せる。デバッガは、`FocusState` にプロジェクト、ファイル、メソッド、文の順に選択内容を保持する。利用者が上位の項目を選び直すと、デバッガは下位の項目の選択を解除する。

デバッガは、$\mathit{place}$ を $\mathit{run}$ とは独立に保持する。$\mathit{run}$ や $\mathit{source}$ を切り替えるときには $\mathit{place}$ を書き換えず、切り替え先の run で対応する位置を特定する。

デバッガは、ビルドごとの番号に加えて、プロジェクトのキーとファイルの相対パスを保持する。そのため、別のビルドを使う run でも、ファイルまでは同じ位置を特定できる。位置の特定方法は、[ui/focus-place.md](../reference/ui/focus-place.md)「場所の特定」に記載する。

次の表は、利用者 1 人が 2 つの視点で、同じ run の異なるファイルを参照する例を示す。利用者は、同じ観測事実を 2 つの異なる関心で参照している。

| 視点 | $\mathit{source}$ | $\mathit{place}$ | 選択した位置を含む範囲 | $\mathit{tick}$ |
|---|---|---|---|---|
| 左 | LIVE | `Calculator.cs` の文 `History.Add(result);` | `Remember`、そのファイル、そのプロジェクト | 最新 |
| 右 | LIVE | `LoopStatus.cs`（ファイルだけを選択） | そのファイル、そのプロジェクト | 固定（tick 120） |

---

## 7. 投影

**投影**は、デバッガが視点 $u$ のペイン $i$ に表示する内容を求める関数である。

$$
\text{ペイン}_i = \mathit{Projection}_i(\mathit{ExecutionFacts}_{\mathit{source}},\ \mathit{ObservationConfiguration},\ \mathit{Binding},\ \mathit{Focus}_u)
$$

$\mathit{Binding}$ は、第 3 節で定義したとおり、$\mathit{ObservationConfiguration}$ とビルドから導く値である。そのため、投影の独立した入力は、観測事実、意図、関心の 3 つである。$\mathit{Projection}_i$ は純関数であり、同じ入力に対して常に同じ表示内容を返す。デバッガが視点 $u$ に表示するのは、$\mathit{PaneArrangement}_u$ に含まれるペインだけである。

利用者が画面の操作で変更するのは、$\mathit{Focus}$ または $\mathit{ObservationConfiguration}$ のどちらかである。観測事実の発生元は、デバッグ対象と、外部から画面を撮影するデバッガだけである。

### 7.1 各ペインの投影

次の表は、各ペインが対象とするコードの範囲、時間の範囲、表示内容を示す。ペイン名は、画面の見出し（`IUiText.PaneTitle`）と同じである。ペインの配置は、[ui/overview.md](../reference/ui/overview.md)「全体レイアウト」に記載する。

表の $t$ は $\mathrm{now}(\mathit{Focus})$ を表し、$\mathit{place}$ は $\mathit{Focus}$ の成分 $\mathit{place}$ を表す。

| ペイン | コードの範囲（空間） | 時間の範囲 | 表示内容 |
|---|---|---|---|
| Explorer、Methods | 各ノード | tick $t$ | 各ノード $n$ の $\mathrm{heat}(n, t)$ |
| Code | $\mathit{place}$ に対応するファイル内の各文 | tick $t$ | 各文の $\mathrm{heat}(s, t)$ と tick $t$ までの最後の hit の値、$\mathit{ObservationConfiguration}$ と $\mathit{Binding}$ を示すアイコン、$\mathrm{held}(t)$ |
| Timeline（上段） | run のすべての文（$\mathrm{within}(\bot)$） | tick の範囲 | tick ごとの実行文数 $\lvert \mathit{Activity}(t) \rvert$ の列ごとの最大値 |
| Timeline（下段） | $\mathit{place} \neq \bot$ の場合の $\mathrm{within}(\mathit{place})$ | tick の範囲 | 各 tick で $\mathrm{within}(\mathit{place}) \cap \mathit{Activity}(t) \neq \emptyset$ が成り立つかどうか、選択した節の配下の出来事の区間 |
| Timeline（マーカー） | run のすべての文（$\mathrm{within}(\bot)$） | tick の範囲 | $\mathit{WaitEvents}$ の開始と終了のマーカー |
| Timeline（`Plugin Track`） | — | tick の範囲 | $\mathit{Frame}$ のサムネイル |
| Trace Log | $\mathit{place}$ の階層と、今のセットに行がある文で絞り込む（既定では run のすべての文） | tick の範囲 | $\mathit{Nodes}$ の階層に沿って並べた $\mathit{TraceHits}$ と $\mathit{WaitEvents}$（時刻順にも切り替え可能） |
| Values | $\mathit{place}$ が文 $s$ なら、その文 | tick $t$ | 文 $s$ で tick $t$ までに発生した最後の hit の値、または関心の hit の値 |
| Observation Sets | — | — | $\mathit{ObservationConfiguration}$ と $\mathit{Binding}$ の一覧 |
| Screen | — | tick $t$ | $\mathit{Frame}(t)$ |

選択した位置によって、デバッガは次のように表示を変える。

- **Timeline**: $\mathit{place}$ が $\bot$ の場合、対象の文が上段と同じになるため、デバッガは下段を空欄にする。$\mathit{occurrence}$ が節の場合、デバッガはその節の配下の出来事の区間を下段に表示する。
- **Trace Log**: デバッガは、ペインが保持する深さまでの $\mathit{place}$ の階層を絞り込みに使う。$\mathit{occurrence}$ に対応する行を選択状態で表示する。
- **Values**: $\mathit{occurrence}$ が hit の場合、デバッガはその hit の値を表示する。Inspect の結果は別の領域に表示する。

各ペインは、空間と時間の 2 つの軸で表した観測事実のうち、上の表に示す範囲を表示する。デバッガが集約に使う単位は、木の階層と tick だけである。
