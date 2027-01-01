# 概念モデル

RealtimeDebugger は、デバッグ対象の実行の一部だけを観測事実として記録する。文を実行したかどうかは常に記録し、変数の値などの詳細は、利用者と AI エージェントが観測設定で指定した文についてだけ記録する。実行中のすべての状態を記録するわけではない。デバッガは、視点ごとの関心に応じて観測事実を各ペインに表示する。

この文書は、実行、意図、観測事実の関係を集合と関数で定義する。意図とは、利用者や AI エージェントが何を観測したいかを指す。

```
実行 ──（意図に当たる部分だけを写す）──▶ 観測事実 ──（視点ごとの関心で切る）──▶ 投影（ペイン）
```

概念モデルの定義は、観測と表示を扱う 2 つの文書に分かれる。

| 文書 | 定義するもの | 節 |
|---|---|---|
| この文書 | 観測の対象と記録内容（空間と時間、実行、意図、観測事実） | 0〜5 |
| [conceptual-model-view.md](conceptual-model-view.md) | 観測事実の表示方法（視点、関心、投影） | 6〜7 |

このモデルでは、デバッガが観測事実を欠損なく受け取ると仮定する。欠損がある場合の扱いは、[recording.md](../reference/recording.md)「記録の保証: 欠損した範囲は必ず記録する」に記載する。

---

## 0. 記法と記号

| 記法 | 意味 |
|---|---|
| $\langle a_1, a_2, \dots \rangle$ | 順序のある列 |
| $2^{X}$ | $X$ のすべての部分集合からなる集合（べき集合） |
| $f : X \to Y$ | $X$ の各要素に $Y$ の要素を 1 つずつ対応付ける関数 |
| $f : X \rightharpoonup Y$ | $X$ の一部の要素にだけ値を定める部分関数（$f : X \to Y \cup \lbrace \bot \rbrace$ と同じ意味） |
| $\bot$ | 値がないこと |
| $h.s$ | 組 $h$ の成分 $s$ |
| $\mathit{Statement}$、$\mathrm{under}$、$\mathit{tick}$ | 大文字で始まる斜体は用語集の語に対応する集合や関数、立体はそれらから導く関数、小文字の斜体は組の成分名を表す |

例えば、$f : Y \to 2^{X}$ は、$Y$ の各要素に $X$ の部分集合を 1 つずつ対応付ける関数である。この文書では、値がない場合があることを、関数では $\rightharpoonup$ で、組の成分では $\bot$ で表す。

次の表は、集合や関数の記号と、名前のもとになった [ubiquitous-language.md](ubiquitous-language.md) の用語との対応を示す。

| 記号 | 用語集の語 | 意味 | 要素の文字 | 節 |
|---|---|---|---|---|
| $\mathit{Statement}$ | `Statement` | 文の集合 | $s$ | 1 |
| $\mathit{ScopeNode}$ | `Scope Node` | プロジェクト、ファイル、メソッドからなる集合 | $n$ | 1 |
| $\mathit{Tick}$ | `Tick` | tick の番号の集合 | $t$ | 1 |
| $\mathit{Thread}$ | — | スレッドの集合 | $\theta$ | 1 |
| $\mathit{Execution}$ | `Execution` | 実行（出来事の列） | $e$ | 2 |
| $\mathit{ObservationConfiguration}$ | `Observation Configuration` | 意図を表す観測設定（観測セットの集まり、今のセット、プロジェクトごとの `Screenshot`） | — | 3 |
| $\mathit{ObservationSet}$、$\mathit{row}$ | `Observation Set`、`Observation Set Row` | 名前を付けた観測設定のまとまりと、その中で 1 つの文に対する設定を表す行 | — | 3 |
| $\mathit{Tracepoint}$、$\mathit{WatchExpression}$、$\mathit{WaitPoint}$、$\mathit{Screenshot}$ | 記号と同名の用語 | 今のセットの行と、セットに関係なく有効な `Screenshot` から導く、現在有効な観測設定 | — | 3 |
| $\mathit{Binding}$ | `Binding Report` | 今のセットの各行をビルドに対応付けられるかどうかの判定結果 | — | 3 |
| $\mathit{ExecutionFacts}$ | `Execution Facts` | 観測事実（5 つの成分の組） | — | 4 |
| $\mathit{Activity}$ | `Execution Activity` | デバッグ対象が各 tick で実行した文の集合（Layer 1） | — | 4.1 |
| $\mathit{TraceHits}$ | `TraceHit` | hit の列（Layer 2） | $h$ | 4.2 |
| $\mathit{Nodes}$ | `Execution Node` | 節の列（Layer 2） | $c$ | 4.2 |
| $\mathit{WaitEvents}$ | `Wait Event` | スレッドが WaitPoint で待機したときの出来事の列 | $w$ | 4.3 |
| $\mathit{Frame}$ | `Screenshot Frame` | デバッガが外部から撮影したデバッグ対象の画面 | — | 4.4 |
| $\mathit{Viewpoint}$ | `Viewpoint` | 視点の集合 | $u$ | 6 |
| $\mathit{PaneArrangement}$ | `Pane Arrangement` | 視点のペインの並び | — | 6 |
| $\mathit{Focus}$ | `Focus` | 関心（視点ごとに 1 つ） | — | 6 |
| $\mathit{Projection}$ | `Projection` | 投影（ペインごとの純関数） | — | 7 |

---

## 1. 空間と時間

- **ビルド**は、計装を有効にしてプロジェクトをビルドした 1 回分の成果物である。デバッガは、ビルドを `BuildId` で識別する。
- **run** は、デバッグ対象の 1 回の起動を表す。デバッグ対象は、1 つの run で 1 つ以上のビルドを読み込む。

**空間**は、コード上の位置を表す。空間の構造は、ビルドごとの `Instrumentation Map` にある文とノードの対応関係で決まる。

$$
\mathit{Statement} = \text{文の集合}, \qquad \mathit{ScopeNode} = \text{ノードの集合}, \qquad \mathrm{under} : \mathit{ScopeNode} \to 2^{\mathit{Statement}}
$$

- **文** $s$ は、コンパイラが生成するシーケンスポイント 1 つに対応する。これは Visual Studio のステップ実行の 1 ステップに相当する。$\mathit{Statement}$ は、デバッグ対象がその run で読み込んだすべてのビルドに含まれる文の集合である。
- **木**は、プロジェクト、ファイル、メソッド、文の順に階層が深くなる包含関係を表す。**ノード** $n$ は、プロジェクト、ファイル、メソッドのいずれかである。
- $\mathrm{under}(n)$ は、ノード $n$ の配下にある文の集合である。例えば、`Calculator.cs` に含まれる文が $s_1, s_2$ だけなら、$\mathrm{under}(\texttt{Calculator.cs}) = \lbrace s_1, s_2 \rbrace$ である。
- $\mathrm{Var}(s)$ は、デバッグ対象が文 $s$ で値を取得する変数を宣言順に並べた列である。対象の変数は、[observation-values.md](../reference/observation-values.md)「変数取得の2フェーズ設計」の `Locals` である。

**時間**の単位は、run ごとに定まる tick である。デバッグ対象は、一定の間隔で観測データをまとめて収集し、デバッガに送信する。収集のたびに番号を 1 つ増やす。

- **tick** $t$ は、前回の収集から番号 $t$ の収集までの区間である。番号は 1 から始まり、同じ run の中でだけ意味を持つ。デバッグ対象は、文を 1 つも実行しなかった区間にも番号を付ける。
- **収集間隔**の既定値は 0.1 秒である。実際の間隔は、接続待ちなどのために変動する。

$$
\mathit{Tick} = \lbrace 1, 2, 3, \dots \rbrace, \qquad \mathrm{tickOf} : \text{実時刻} \to \mathit{Tick}, \qquad \mathrm{at} : \mathit{Tick} \to \text{実時刻}
$$

- $\mathrm{tickOf}(\tau)$ は、デバッグ対象が実時刻 $\tau$ の後に初めて観測データを収集したときの番号である。
- $\mathrm{at}(t)$ は、デバッグ対象が番号 $t$ の観測データを収集した実時刻であり、区間の終了時刻に当たる。
- $\mathit{Thread}$ はスレッドの集合であり、$\theta$ はその要素である。

次の表は、デバッグ対象が約 0.1 秒ごとに観測データを収集する場合の例を示す。

| tick の番号 | 区間（おおよそ） |
|---|---|
| 1 | 〜 10:00:00.100 |
| 2 | 10:00:00.100 〜 10:00:00.200 |
| 3 | 10:00:00.200 〜 10:00:00.300 |

この例では、$\mathrm{tickOf}(\text{10:00:00.250}) = 3$ であり、$\mathrm{at}(3) \approx \text{10:00:00.300}$ である。

---

## 2. 実行

$$
\mathit{Execution} = \langle e_1, e_2, \dots \rangle, \qquad e = (s, \theta, \tau, \sigma)
$$

実行 $\mathit{Execution}$ は、**出来事** $e$ の列である。各出来事は、実時刻 $\tau$ に、デバッグ対象が状態 $\sigma$ にあるときに、スレッド $\theta$ が文 $s$ に到達したことを表す。$\sigma$ は、その時点のデバッグ対象のメモリ全体の内容である。RealtimeDebugger は $\mathit{Execution}$ の全体ではなく、一部だけを観測事実として記録する。

- 文 $s$ は $\mathit{Statement}$ の要素であるため、フレームワークなどの計装していないコードの実行は、出来事に含まれない。
- デバッグ対象が値の取得や Inspect の式の評価のために呼び出す getter や `ToString` の中で、スレッドが文に到達しても、RealtimeDebugger はその到達を出来事に含めない。この処理を `Observation Suppression` と呼ぶ。

---

## 3. 意図

利用者と AI エージェントだけが、観測設定で表す意図を変更できる。デバッガは、run が変わっても意図を保持する。

利用者や AI エージェントは、**式**で変数を起点に取得する値を指定する。式の文法は C# の部分集合であり、比較演算子、算術演算子、`?.`、`??` などの演算子とメソッド呼び出しを含む。RealtimeDebugger は、デバッグ対象が式の評価中に実行するコードを制限しない。式の文法は、[observation-values.md](../reference/observation-values.md)「Watch Expression による変数展開」に記載する。

```
式 ::= 変数 | 式.メンバー | 式[式, …] | (型)式 | new 型(式, …) | リテラル | (式)
```

$\mathrm{Expr}(s)$ は、文 $s$ に設定できる式の集合である。式に含まれるすべての変数が $\mathrm{Var}(s)$ に含まれることが条件である。

$$
\mathit{ObservationConfiguration} = (\mathit{Sets}, \mathit{current}, \mathit{Screenshots}), \qquad \mathit{Sets} : \text{id} \rightharpoonup \mathit{ObservationSet}, \qquad \mathit{Screenshots} : \text{プロジェクト} \rightharpoonup \text{Window Selector}
$$

$$
\mathit{ObservationSet} = (\mathit{name}, \mathit{note}, \mathit{rows}), \qquad \mathit{row} = (s, \mathit{trace}, \mathit{wait}, \mathit{note}, \mathit{anchor}), \qquad \mathit{trace} = (\mathit{enabled}, \mathit{exprs})
$$

- **観測セット**は、名前を付けた観測設定のまとまりである。有効な観測セットは、$\mathit{current}$ が指す「今のセット」だけである。今のセットは常に 1 つあり、初期値は `default` である。
- **観測セットの行** $\mathit{row}$ は、1 つの文 $s$ に対する設定を表す。各行には、値の記録、待機時間、注記、文の手がかりがある。
  - **値の記録** $\mathit{trace}$ は、記録が有効かどうかを表す $\mathit{enabled}$ と、追加で値を取得する式の列の組である。各式は $\mathrm{Expr}(s)$ の要素である。デバッガは、値の記録を無効にしても式を保持する。値の記録の設定がない場合、$\mathit{trace}$ は $\bot$ である。
  - **待機時間** $\mathit{wait}$ は、ミリ秒単位の時間または無期限を表す。待機の設定がない場合、$\mathit{wait}$ は $\bot$ である。値の記録とは異なり、待機には設定の有無だけがあり、有効と無効の切り替えはない。
  - **文の手がかり** $\mathit{anchor}$ は、行を設定した時点の文のファイル、メソッド名、文のテキスト、同じテキストの文の中での出現順を表す。デバッガは、この情報を使って、ビルドが変わったときに同じ番号が別の文を指していないかを判定する。
- **画面の撮影設定** $\mathit{Screenshots}$ は、観測セットに属さない。利用者や AI エージェントが今のセットを切り替えても、撮影設定は変わらない。

デバッガは、今のセットの行から、各文で有効な観測設定を求める。次の表で、$r(s)$ は、今のセットの中で、文 $s$ または $s$ と起点が同じ文を指す行を表す。起点が同じ文とは、同じファイル内で開始位置が同じ文である。該当する行がない場合、$r(s)$ は $\bot$ である。

| 記号 | 型 | 導き方 |
|---|---|---|
| $\mathit{Tracepoint}$ | $\mathit{Statement}$ の部分集合 | $r(s)$ で値の記録 $\mathit{trace}$ が有効な文 $s$ の集合 |
| $\mathit{WatchExpression}$ | $\mathit{Tracepoint} \to$ 式の列 | $r(s)$ の $\mathit{trace}$ に含まれる式の列 |
| $\mathit{WaitPoint}$ | $\mathit{Statement} \rightharpoonup$ ミリ秒単位の時間または無期限 | $r(s)$ の $\mathit{wait}$（$\mathit{trace}$ とは独立） |
| $\mathit{Screenshot}$ | run $\rightharpoonup$ `Window Selector` | $\mathit{Screenshots}$ のうち、その run で実行するプロジェクトの対象とサイズの指定がすべて同じなら指定の対象、1 つでも異なれば値なし（Invalid） |

デバッガは、今のセット以外の観測セットの行を意図として保持するが、適用しない。$\mathit{trace}$ が無効な行についても、値の記録の設定と式を保持するが、適用しない。

例えば、$s$ を `Calculator.Remember` の文 `History.Add(result);` とする。$\mathrm{Var}(s)$ は `this`、`result` の順に並ぶ列である。利用者が $\mathit{WatchExpression}(s)$ に `this.History.Count` を 1 つ設定すると、デバッグ対象は文 $s$ に到達するたびに 3 つの値を記録する（4.2）。

デバッガは、今のセットの各行をビルドに対応付けられるかどうかを、ビルドごとに判定する。$\mathit{Binding}$ は、行とビルドの組に対して Bound、Unbound、Invalid のいずれかを返す関数である。判定結果は、意図とビルドの `Instrumentation Map` から導く値であり、観測事実でも意図でもない。

| 値 | 意味 |
|---|---|
| Bound | 行が指す文がそのビルドにあり、デバッガが行を文に対応付けられる |
| Unbound | 行が指す文がそのビルドにないか、文の手がかりがその番号の文と一致しない |
| Invalid | 同じ文、または起点が同じ文を指す行が 2 つあるなど、設定に矛盾がある |

設定に矛盾がある場合、デバッガは行に優先順位を付けず、矛盾するすべての行を Invalid と判定する。

`Screenshot Coverage` は、デバッガが $\mathit{Screenshot}$ の設定に従って画面を撮影できている区間を表す。Watch Expression のコンパイル結果は $\mathit{Binding}$ に含まれない。デバッグ対象は、コンパイルの成否を `Applied Report` で返す。

---

## 4. 観測事実

観測事実 $\mathit{ExecutionFacts}$ は、次の 5 つの成分の組である。

$$
\mathit{ExecutionFacts} = (\mathit{Activity}, \mathit{TraceHits}, \mathit{Nodes}, \mathit{WaitEvents}, \mathit{Frame})
$$

**4.1 $\mathit{Activity}$: Layer 1**

デバッグ対象は、すべての文を常に観測する。Layer 1 では、デバッグ対象は、各 tick でそれぞれの文を実行したかどうかだけを記録する。

$$
\mathit{Activity} : \mathit{Tick} \to 2^{\mathit{Statement}}, \qquad
\mathit{Activity}(t) = \lbrace\, e.s \mid e \in \mathit{Execution},\ \mathrm{tickOf}(e.\tau) = t \,\rbrace
$$

第 1 節の例で、デバッグ対象が 10:00:00.250 に文 $s_7$ を、10:00:00.280 に文 $s_9$ を実行した場合、$\mathit{Activity}(3) = \lbrace s_7, s_9 \rbrace$ である。同じ区間でデバッグ対象が $s_7$ を 100 回実行しても、この集合は変わらない。

デバッガは、$\mathit{Activity}$ から、文またはノード $x$ の最終実行 tick と Heatmap の濃淡を求める。ノードの最終実行 tick は、配下の各文の最終実行 tick の最大値である。

$$
\mathrm{last}(s, t) = \max \lbrace\, t' \le t \mid s \in \mathit{Activity}(t') \,\rbrace, \qquad \mathrm{last}(n, t) = \max_{s \in \mathrm{under}(n)} \mathrm{last}(s, t)
$$

$$
\mathrm{heat}(x, t) = \mathrm{fade}(t - \mathrm{last}(x, t))
$$

- $\mathrm{last}$ は、最後に実行した tick を表す。デバッガは、この tick を起点に経過 tick 数（`Age`）を数える。デバッグ対象が一度も実行していない場合、$\mathrm{last}$ は $\bot$ であり、$\mathrm{heat}$ は 0 である。
- $\mathrm{fade}$ は、経過 tick 数が増えるにつれて濃淡を表す値（`Intensity`）が 0 まで減少する関数である。デバッガの UI が減少の仕方を決める。

**4.2 $\mathit{TraceHits}$: Layer 2**

デバッグ対象は、Tracepoint が有効な文についてだけ、その文に到達するたびに hit を記録する。

$$
\mathit{TraceHits} = \langle h_1, h_2, \dots \rangle, \quad h = (s, \theta, \tau, t, v, \mathit{node}), \qquad \mathit{Nodes} = \langle c_1, c_2, \dots \rangle, \quad c = (\mathit{id}, \mathit{parent}, s, \theta, n)
$$

$$
s \in \mathit{Tracepoint}, \qquad t = \mathrm{tickOf}(\tau), \qquad v = \mathrm{eval}\big(\mathrm{Var}(s) \mathbin{+\!\!+} \mathit{WatchExpression}(s),\ \sigma\big)
$$

- **hit と値**: $\mathit{Execution}$ の中で、文 $s$ が $\mathit{Tracepoint}$ に含まれる出来事 1 つに、hit $h$ が 1 つ対応する。
  - $\mathbin{+\!\!+}$ は列の連結を表す。$\mathrm{eval}$ は、デバッグ対象が状態 $\sigma$ で列の各式を評価した結果を、同じ順に並べた列を返す。
  - デバッグ対象は、時刻 $\tau$ を取得してから変数の値と Watch Expression の評価結果を取得し、その後で文を実行する。
  - デバッグ対象は、既定では、変数の値と Watch Expression の評価結果を、どちらも深さ 0 の要約として記録する。要約には値の文字列表現だけが含まれ、メンバーの値は含まれない。利用者は、行ごとに変数の記録を省略でき、式ごとに記録範囲を指定できる。記録範囲を指定した式の結果には、メンバーや要素の値も含まれる。利用者や AI エージェントは、後から Inspect でメンバーの値を読み取る。
- **メソッドの節**: 対象は、$\mathit{Tracepoint}$ または $\mathit{WaitPoint}$ の設定がある文を含むメソッドである。デバッグ対象は、スレッド $\theta$ がそのメソッドに入るたびに節 $c$ を 1 つ作成する。$s$ はメソッドの入口の文を表し、$n = 0$ である。
  - $\mathit{parent}$ は、呼び出し時にスレッド $\theta$ で実行中だった節から決まる。実行中の節がなければ、$\mathit{parent}$ は $\bot$ である。
  - その節のループ内の文から呼び出した場合、$\mathit{parent}$ は、その文を直接囲むループの、実行中の周の節を指す。
  - その節のループの外の文から呼び出した場合、$\mathit{parent}$ はその節自体を指す。
  - ただし、ループの先頭の文で列挙を開始したイテレータの節では、$\mathit{parent}$ は、外側のループの実行中の周の節を指す。外側のループがなければ、$\mathit{parent}$ はその節自体を指す。
- **ループの周の節**: デバッグ対象は、節の中のループで hit または待機が発生した場合、その 1 周（`Loop Iteration`）を表す節を作成する。その周で呼び出したメソッドに節がある場合も、デバッグ対象はその周の節を作成する。
  - $s$ はループの先頭の文を表す。$n \ge 1$ は、スレッドがその文に到達した回数を表す。
  - $\mathit{parent}$ は、外側のループの周の節を指す。外側のループがなければ、$\mathit{parent}$ はその節自体を指す。
- **hit が属する節**: $h.\mathit{node}$ は、hit $h$ の文を直接囲むループで、hit が発生した周の節を指す。文がループの外にあれば、$h.\mathit{node}$ はメソッドの節を指す。文がどの節にも属さなければ、$h.\mathit{node}$ は $\bot$ である。
- **実行の木**: `Execution Tree` は、$\mathit{parent}$ が表す親子関係からなる森である。実行の木は観測事実そのものではなく、$\mathit{Nodes}$ から導く木構造である。

**4.3 $\mathit{WaitEvents}$: 実行制御の出来事**

$\mathit{WaitEvents}$ は、スレッドが WaitPoint で待機したときの出来事の列である。

$$
\mathit{WaitEvents} = \langle w_1, w_2, \dots \rangle, \qquad w = (k, s, \theta, \tau, t, \mathit{node})
$$

- **種別** $k$ は、待機の開始または待機の終了を表す。待機の開始は、待機時間の上限を持つ。上限がない待機は無期限である。
- **待機した節** $w.\mathit{node}$ は、待機時にスレッド $\theta$ で実行中だった節を指す。節の決め方は $h.\mathit{node}$ と同じである（4.2）。1 回の待機の開始と終了は、同じ節を指す。
- **停止中のスレッド**: $\mathrm{held}(t)$ は、tick $t$ までに待機を開始し、まだ終了していないスレッドについて、文、スレッド、節を組にした集合（`Held`）である。待機時間の上限の有無は問わない。$\mathrm{held}(t)$ は、デバッグ対象が送信する状態であり、観測事実である。$\mathit{WaitEvents}$ の待機の開始と終了は、この状態が変化した時点の出来事である。

**4.4 $\mathit{Frame}$: 外部観測**

$\mathit{Frame}(t)$ は、デバッガがデバッグ対象の外部から tick $t$ までに撮影した画面のうち、最も新しい 1 枚を表す。

$$
\mathit{Frame} : \mathit{Tick} \rightharpoonup \text{画面}, \qquad \mathit{Frame}(t) = t \text{ 以下で最新の 1 枚}
$$

$\mathit{Frame}(t)$ が値を持つのは、tick $t$ が `Screenshot Coverage` の区間内にある場合だけである。区間外の画面の内容は不明である。

**4.5 各成分が持たない情報**

次の表は、RealtimeDebugger が設計上、観測事実の各成分に含めない情報を示す。これらの情報がないことは、記録の欠損ではない。

| 成分 | 持たない情報 |
|---|---|
| $\mathit{Activity}$ | 実行回数、tick 内の実行順序、スレッド、状態 $\sigma$ |
| $\mathit{TraceHits}$ | $\mathit{Tracepoint}$ に含まれない文に関するすべての情報、状態 $\sigma$ のうち式で指定しなかった部分 |
| $\mathit{Nodes}$ | 節の時刻と終了に関する情報、$\mathit{Tracepoint}$ も $\mathit{WaitPoint}$ もないメソッドの呼び出し、hit も待機も発生せず、節のあるメソッドも呼び出さなかった周、別のスレッドに処理を渡した箇所とその処理との対応関係 |
| $\mathit{Frame}$ | `Screenshot Coverage` の区間外の画面 |

---

## 5. 観測事実の保存先と、観測事実でないもの

- **LIVE** で参照するのは、実行中の run の観測事実である。デバッガは、`Flight Recorder` に直近の一定時間分の $\mathit{ExecutionFacts}$ を常に保持する。デバッガが新しい tick を受信するたびに、最新の tick が変わる。
- **Recording** は、デバッガが $\mathit{ExecutionFacts}$ のうち一定範囲の tick の記録をファイルにコピーしたものである。Recording の型は $\mathit{ExecutionFacts}$ と同じである。最新の tick は記録の末尾の tick であり、変化しない。
- **Inspect** は、デバッグ対象が最後の hit で取得したオブジェクトへの参照を使って、後から値を読み取るための問い合わせである。Inspect の結果は観測事実ではないため、$\mathit{ExecutionFacts}$ には含まれない。

視点と関心の定義は [conceptual-model-view.md](conceptual-model-view.md) の第 6 節に、投影の定義は第 7 節に記載する。
