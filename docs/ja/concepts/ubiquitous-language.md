# ユビキタス言語（用語集）

## この文書の位置づけ

この文書は、RealtimeDebugger の概念を表す用語を定義する用語集であり、用語の正本である。用語集の 5 列は、英語の正式名称、日本語の呼び名、定義、実装、詳細を定める文書（権威）を示す。開発者は文書とコードの両方で英語の正式名称を使う。

- **定義**: 執筆者は定義を 1〜2 文で書き、日付、作業の番号、数値、API 名を含めない。「権威」列には詳細を定める文書と節を示す。節名には見出しの先頭部分を使い、副題や日付を省く
- **実装**: 執筆者は代表的な型を 1 つ挙げる。`XxxBuffer`、`XxxOptions`、`XxxService` などの実装上の部品名は用語集に含めず、コードの XML ドキュメントで説明する
- **日本語**: 執筆者は、関心、投影、断面、読み取りインターフェース、ペインなど、詳細を定める文書にある日本語の呼び名だけを併記する。日本語の呼び名がない場合は、訳語を作らず「—」と書く
- **型名とメンバー名**: [coding-standards.md](../development/coding-standards.md)「命名規則」は、推奨する形式、避ける形式、境界ごとの接尾辞を定める

開発者は、機能の追加や大規模な変更を設計、実装する前に、この用語集を見直し、必要に応じて用語を追加または修正する。

---

## 骨格: 2 本の軸

| 分類の基準 | 区分 | 日本語 | 英語の正式名称 |
|---|---|---|---|
| 観測での役割 | 観測するプログラム、観測の対象となるプログラム | デバッガ、デバッグ対象 | `Debugger` / `Debuggee` |
| 情報の種類 | 意図、事実、命令 | 意図（観測設定）、観測事実、命令 | `Observation Configuration` / `Execution Facts` / `Command` |
| どこから観測するか | 内部、外部 | 計装による観測、外部観測 | `Runtime Observation` / `External Observation` |

「どこから観測するか」の基準は、データの所在ではなく、どのプログラムが観測設定に従って処理するかである。デバッガが設定を送信し、デバッグ対象の計装コードが処理する `Tracepoint`、`Watch Expression`、`WaitPoint` は内部からの観測である。デバッグ対象内で動作する収集処理も同じ分類になる。デバッガ自身が処理する `Screenshot` は外部観測である。例えば、デバッガ自身がデータベースに問い合わせる機能を仮に追加した場合、取得する対象がアプリの状態であっても、その機能は外部観測に当たる。

デバッガは、内部と外部の観測で、観測設定の管理先（`Observation Configuration`）と観測事実の保存先（`Flight Recorder`）をそれぞれ 1 つに統一する。観測の種類によって異なるのは、処理を実行するプログラムと、観測設定を対象に対応付けるキーだけである。付加情報を扱う拡張の単位である `Plugin` は、内部と外部のどちらでも使用できる。

次の表は、意図、事実、命令を、テキスト、メモリ、通信でどのように表すかを示す。

| 情報の種類 | テキスト（`.rtd/`） | デバッガのメモリ | 通信（Protocol） |
|---|---|---|---|
| 意図 `Observation Configuration` | `Observation Configuration File`（永続化） | デバッガが保持する正本（Source of Truth） | デバッガは Control Channel で `Observation Configuration Message` を送信し、`Control API` で外部から設定を受け付ける |
| 事実 `Execution Facts` | `Execution Facts as Text`、`Recording` | Observation の `Flight Recorder`、UI の `Observation State Store` | デバッガは Observation Channel で `ObservationTick` を受信し、`Control API` で外部にライブの記録を返す |
| 命令 `Command` | なし | `Command`（`Inspect`、`Freeze`） | デバッガは Control Channel で `Inspect` を送信し、`Control API` で外部から命令を受け付ける |

デバッガは意図と事実の正本をメモリに保持する。テキストは意図の永続化と事実の保全に使う。利用者と AI エージェントが観測設定ファイルを直接編集できるのは、デバッガの停止中だけである。稼働中は `Control API` または UI から命令を送って設定を変更する。命令にはテキスト形式がない。理由は [configuration.md](../reference/configuration.md)「観測設定の正本と変更の経路」に記載する。

## 語をつないだ文

次の 2 文は、英語の正式名称を使って RealtimeDebugger の動作を説明する。

> デバッグ対象は、Execution Activity と Trace を記録する Runtime Observation を行い、Execution Activity Snapshot と Trace のデータを含む ObservationTick を送信する。
> デバッガは ObservationTick を受信して ObservedProcess と ObservedProject の階層を保持し、デバッガ UI は Instrumentation Map を使って Heatmap と Trace を表示する。

デバッグ対象の Instrumentation では、`Runtime Instance` が `Emit` で観測データを送信する。デバッガの Observation では、`ProcessRepository` が `ObservedProcess` の下に `ObservedProject` がある階層から集約を取得する。デバッガ UI では、`Pane` が `Observation State Store` のデータを `Projection` で表示用に変換する。開発者は主要なクラス、文書、公開 API の名前に、できる限り上の 2 文の語を使う。

---

## 観測の 2 層

`Runtime Observation` は、実行活性を観測する `Layer 1` と詳細観測を行う `Layer 2` の 2 層から成る。次の表は、デバッグ対象が事実を観測してからデバッガが表示するまでの各段階で、両層の用語がどう対応するかを示す。

| 段階 | Layer 1 `Execution Activity` | Layer 2 `Trace` |
|---|---|---|
| 観測の対象 | デバッグ対象が各 tick で実行した文 | 通過 1 回ごとの `TraceHit` と `Trace Value` |
| 観測設定 | なし（常時有効） | `Tracepoint`、`Watch Expression` |
| デバッグ対象の現在値 | 現在の tick のビット列。デバッグ対象は送信のたびにビットをクリアする | `Latest Trace Value Snapshot`（`Inspect` の評価対象） |
| デバッグ対象の送信単位 | `Execution Activity Snapshot` | `Trace Event`（`TraceHit` と `Wait Event`） |
| 通信 | デバッグ対象は両層のデータを同じ tick の `ObservationTick` に含めて送信する | 同左 |
| Observation の tick ごとの記録 | `Activity Diff` と `Baseline` | `Trace Tick Record` |
| Observation の履歴の保持範囲 | `Flight Recorder` の保持範囲は Layer 1 が決める | `Flight Recorder` は Layer 1 と同じ範囲を保持する |
| 保持範囲から読み取る履歴 | `Activity Tick History` | `Trace Tick History` |
| UI ストアの断面 | 文ごとに最後に実行した tick | `Latest Recorded Value` |
| UI での表示 | `Heatmap` | `Trace Log`、`Inline Value` |
| session と Recording のファイル | `execution-activity`、`execution-timeline` | `trace-log` |

- Layer 1 は常時観測する層であるため、観測設定を必要としない
- `Activity Diff` と `Trace Tick Record` は同じ段階の用語である。名前が異なるのは、前者が差分を、後者がレコードを表すためである
- 開発者は `Execution Activity` の派生語では `Execution` を省き、`Activity Xxx` の形式で書く。例は `Activity Diff` と `Activity Tick History` である
- `External Observation` は外部からの観測を指し、どちらの層にも属さない。デバッガは `Screenshot` などの外部観測でも、両層と同じ手順で事実を保持し、`Freeze`、読み取り、UI での表示を行う。用語は E' 節で定義する
- この表は用語の対応だけを示す。保存先ごとのデータの種類、保持範囲の長さ、上限、破棄の条件は [observation-store.md](../internals/observation-store.md)「観測事実の保持と取り出し」に記載する

---

## 用語集

### A. 対象（何を観測するか）

| 用語 | 日本語 | 定義 | 実装 | 権威 |
|---|---|---|---|---|
| `Process` | — | デバッガが観測する実行中の OS プロセス。デバッガはこのプロセスを観測対象の階層の最上位に置く | `ObservedProcess` | [module-structure.md](../development/module-structure.md)「Observation（デバッガ側）」 |
| `Run` | — | デバッグ対象のプロセスの 1 回の起動。デバッグ対象は起動時に run id を生成し、接続のたびに同じ ID を申告する。デバッガは観測事実を接続別ではなく run 別に記録し、再起動後の実行は必ず別の run として扱う。開始時刻はプロセスではなく、デバッグ対象内の RealtimeDebugger のランタイムの起動時刻である | `RunState`（UI）、`RunStartedAt` | [configuration-persistence.md](../internals/configuration-persistence.md)「観測事実の run 次元（Run）」 |
| `RunId` | run id | `Run` の識別子（GUID）。デバッガは観測事実の記録、観測設定の対応付け、命令の対象の指定にこの識別子を使う。OS のプロセス ID である ProcessId は `Run Summary` のメタデータに含めるが、run の識別には使わない | `ObservedProcess.RunId` | [configuration-persistence.md](../internals/configuration-persistence.md)「識別子の語彙」 |
| `BuildId` | — | プロジェクトのビルドとその `Instrumentation Map`、`Build Snapshot` を指す識別子（GUID）。通信と公開 API でプロジェクトの実体を識別する唯一の ID であり、プロセス内の一時 ID はない。デバッガは `RunId` と `BuildId` の組で観測事実を区別して保存し、読み取る | `ObservedProject.BuildId` | [configuration-persistence.md](../internals/configuration-persistence.md)「識別子の語彙」 |
| `Run Summary` | run の外形メタ | 利用者が付けたラベル、エントリアセンブリ、マシン名など、run の特徴を示すメタデータ。デバッガは再起動の前後で論理的に同じプロセスかどうかを確定せず、記録を読む側がこの情報を基に判断する | `RunSummary`（Observation Public の Control API と UI ストアで共通） | [configuration-persistence.md](../internals/configuration-persistence.md)「観測事実の run 次元（Run）」 |
| `Project` | — | 1 つのプロセスに属する観測単位。デバッガは必ず `Process` の下に置き、単独では扱わない | `ObservedProject` | [module-structure.md](../development/module-structure.md)「Observation（デバッガ側）」 |
| `Runtime Instance` | — | デバッグ対象内で計装済みのプロジェクトを表すインスタンス。Transformation はプロジェクトごとに派生型を生成する。計装ランタイムは登録時に、Instrumentation Domain の集約である `ProjectRuntimeState` をインスタンスに関連付ける。Observation はこのインスタンスを `ObservedProject` として観測する | `ProjectRuntimeInstanceBase` | [module-structure.md](../development/module-structure.md)「Instrumentation（計装・トレース実行側）」 |
| `Statement` | 文 | Layer 1 と Layer 2 が共通で参照するソースコード上の観測点。コンパイラが出力するシーケンスポイント 1 つに対応する。単位は Visual Studio のステップ実行やブレークポイントと同じで、C# の文法上の文とは一致しない | `StatementId` | [observation.md](../reference/observation.md)「観測の2層構造」 |
| `Scope Node` | ノード | プロジェクト、ファイル、メソッド、文の順に構成する階層のうち、文より上にあるノード。各ノードは配下の文の集合を持つ。`Scope Tree` はこの階層を表示する投影である | — | [conceptual-model.md](conceptual-model.md)「1. 空間と時間」 |
| `Statement Start` | 起点 | 同じファイルで開始行と開始列が一致する文の集合。通常は 1 文だが、record の位置指定プロパティの get と init などでは 2 文になる。デバッガは同じ起点のすべての文に観測セットの行を適用し、色分けと選択も起点単位で行う。起点は `Focus` の「場所」とは異なる | `StatementStarts` | [observation.md](../reference/observation.md)「Tracepoint の制御」 |
| `StatementId` | — | `Statement` の識別子。デバッガは Heatmap、Tracepoint、Watch Expression で、この識別子を使って UI と実行データを対応付ける | `StatementId` | [observation.md](../reference/observation.md)「観測の2層構造」 |
| `ProjectStableKey` | — | `.rtd/` が示すルートからのプロジェクトの相対パス。Unity ではプロジェクトのパスに `/<アセンブリ名>` を付ける。再ビルドやマシンの違いで変わらないため、デバッガは観測設定でのプロジェクトの指定と、`RunId` と `BuildId` の組で区別する観測事実の検索に使う。`.rtd/` の管理範囲外のプロジェクトにはこのキーがない | `ProjectStableKey`（`Instrumentation Map` の項目） | [configuration-persistence.md](../internals/configuration-persistence.md)「プロジェクトの安定キー（ProjectStableKey）」 |
| `Instrumentation Map` | — | ソースコードの構造、実行時の識別子、Watch Expression の対応を示す静的なデータ。Transformation がビルド時に生成する | `ProjectInstrumentationMap` | [module-structure.md](../development/module-structure.md)「Protocol（共有基盤）」 |
| `Build Snapshot` | — | BuildId ごとに保存するビルド時点のソースコードと `Instrumentation Map`。デバッガは過去の run や Recording を表示するときに、このスナップショットを当時のコードの正本とする。スナップショットにはソースがすべてそろっているかどうかと、不足しているファイルごとの理由を必ず記録する | `BuildSnapshotStore`、`BuildSnapshotState` | [recording.md](../reference/recording.md)「ビルドスナップショット」 |
| `Instrumentation Marker` | 計装の切り替えファイル | デバッガが起動時に作成し、ビルドが読み取る作業ツリーごとの設定ファイル `.rtd/instrument.props`。ファイルがあり、設定が有効な間は、ビルドは、その作業ツリー配下のプロジェクトを Debug 構成でビルドするときに計装する | `InstrumentationMarkerFile` | [code-transformation.md](../internals/code-transformation.md)「コード変換方式」 |
| `Source Drift` | — | ディスク上の現在のソースと表示対象のビルドのソースとの不一致。デバッガは登録時に両者を照合し、結果を事実として保持する。UI はディスク上のソースを表示するときに不一致を警告する | `SourceDriftReport` | [ui/overview.md](../reference/ui/overview.md)「表示するソースコードの意味論」 |
| `Source Authority` | — | UI がファイルごとに表示するソースの取得元。UI は `Build Snapshot` を正本とし、そこにないファイルだけをディスクから読み取る。その場合はビルド時のソースではないことを明示し、不一致を警告する。どちらにもファイルがない場合はソースを表示しない | `SourceAuthority` | [ui/overview.md](../reference/ui/overview.md)「表示するソースコードの意味論」 |

### B. 観測（Runtime Observation）

| 用語 | 日本語 | 定義 | 実装 | 権威 |
|---|---|---|---|---|
| `Runtime Observation` | 観測 | デバッグ対象が計装コードで実行の事実を内部から送信し、デバッガが受信する観測。`Layer 1` と `Layer 2` の総称には `Trace` ではなくこの語を使う。外部からの観測は `External Observation` と呼ぶ | `RuntimeObservationEmitter` | [observation.md](../reference/observation.md)「観測の2層構造」 |
| `External Observation` | 外部観測 | デバッガ自身が外部からデバッグ対象を観測し、tick をキーに結果を記録すること。計装コードを使う `Runtime Observation` とは異なり、デバッガはデバッグ対象に何も送信しない。最初の例は `Screenshot` である | `ScreenshotCaptureWorker`（最初の例） | [recording.md](../reference/recording.md)「外部観測: Screenshot」 |
| `Plugin` | プラグイン | tick をキーに `Layer 1` と `Layer 2` 以外の付加情報を収集する拡張の単位。保持範囲、`Freeze`、読み取り方法は `Flight Recorder` と共通で、UI は `Plugin Track` と `Screen` に結果を表示する。処理の実行主体や収集処理の配置先によって用語を区別しない。最初の例は `Screenshot` である | `Screenshot` が最初の例。汎用の基盤には対応していない（未実装: [B059](../development/backlog.tsv)） | [recording.md](../reference/recording.md)「外部観測: Screenshot」 |
| `Execution` | 実行 | デバッグ対象が計装済みの文に到達するたびに発生する出来事の列。各出来事は文、スレッド、実時刻、その時点のすべての状態を含む。RealtimeDebugger は実行全体を記録せず、意図に該当する部分だけを `Execution Facts` として記録する | — | [conceptual-model.md](conceptual-model.md)「2. 実行」 |
| `Execution Facts` | 観測事実 | 観測の結果を表すデータ。意図を表す `Observation Configuration` とは異なり、RealtimeDebugger だけが書き込む | `ObservationTickUpdate` | [configuration.md](../reference/configuration.md)「観測設定の正本と変更の経路」 |
| `Layer 1` | — | デバッグ対象が各 tick でどの文を実行したかを、設定なしで常時観測する層 | `Execution Activity` | [observation.md](../reference/observation.md)「Layer 1: Execution Activity（実行活性）」 |
| `Layer 2` | — | デバッグ対象が `Tracepoint` のある文を実行するたびに詳細を記録する層 | `Trace` | [observation.md](../reference/observation.md)「Layer 2: Trace（詳細観測）」 |
| `Tick` | — | デバッグ対象が観測データをまとめて送信し、デバッガが処理する 1 周期。時間軸の基本単位であり、run 内では単調増加する `TickSeq` で識別する。複数の run やマシンの記録を並べる場合は、記録を読む側が実時刻を使う | `TickSeq` | [recording.md](../reference/recording.md)「時間軸」 |
| `ObservationTick` | — | 1 つのプロセスの 1 tick 分の `Execution Activity`、`Trace Event`、停止中のスレッドの一覧を同じ時点のデータとしてまとめた単位。開発者は公開 API の名前にこの語を使う | `ObservationTickUpdate`、`DebuggerHost.ObservationTickReceived` | [protocol.md](../internals/protocol.md)「Tick 統合メッセージ」 |
| `Emit` | — | デバッグ対象が実行データを送信する処理のエントリポイント。開発者はモジュール名と一連のメソッド名の接頭辞にこの語を使い、型名には使わない | `Emit`、`EmitTraceValues` などのメソッド | [module-structure.md](../development/module-structure.md)「Instrumentation（計装・トレース実行側）」 |
| `Observation Suppression` | — | 観測処理から計装コードに再入した場合に、デバッグ対象が観測の記録を抑止するスレッドごとのスコープ。観測処理自体が新たな観測の対象にならないことを保証する | `ObservationSuppression` | [inspect-and-waitpoint.md](../internals/inspect-and-waitpoint.md)「Observation Suppression」 |
| `Observation Loss` | — | 処理経路での観測事実の欠損。破棄した側が必ず件数を数え、出力に `Lost Window` として記録する。破棄した箇所によって `Source Loss`、デバッガの tick 処理での欠損（`debugger`）、`Writer Loss` に分ける。デバッガは最初の 2 種を tick 内の同じ系列に記録し、読み取り時にも同じ系列で返す | `ObservationLossEntry`、`LostWindow` | [recording.md](../reference/recording.md)「欠損の記録方針」 |
| `Source Loss` | — | デバッグ対象が送信前にデータを破棄したことによる `Observation Loss`。デバッグ対象はプロジェクトごとに件数を数え、tick に含めて送信する。`Trace Event` は末尾から破棄し、最初に破棄した番号を記録する。RealtimeDebugger 内部の不整合で破棄または短縮した分は、種別を問わず `internal` として集計する | `ObservationTickMessage`（lost の件数） | [recording.md](../reference/recording.md)「欠損の記録方針」 |
| `Writer Loss` | — | デバッガの書き込み処理で発生する `Observation Loss`。書き込み量が増えても tick 処理を待たせないためにデバッガがデータを破棄する場合と、書き込みに失敗する場合がある | `TraceLogSessionWriter` | [recording.md](../reference/recording.md)「欠損の記録方針」 |
| `Lost Window` | — | `Observation Loss` の集計単位。デバッガは帰属先、破棄した箇所、理由、tick の範囲、件数を trace-log の 1 行に記録する | `LostWindow` | [recording.md](../reference/recording.md)「欠損の記録方針」 |
| `Run End` | run の終わり | デバッガが切断前に終了通知を受信したかどうかを示す現在の状態。受信した場合は completed、受信しなかった場合は disconnected である。後者では、最後に受信した tick より後の状態は分からない。同じ run が再接続すると、デバッガは終了状態を解除する | `RunEnd`、`RunEndKind` | [recording.md](../reference/recording.md)「欠損の記録方針」 |
| `Observation Usage` | 使用量 | run ごとの観測の使用量。デバッガは 1 周期の出来事の数、1 メッセージのサイズ、周期の長さ、値の取得時間、履歴をさかのぼれる時間の現在値を示す。上限がある項目には上限も併記する。使用量は事実の列に記録せず、履歴を保持しない。上限を超えて破棄した分は `Observation Loss` として記録する | `ObservationUsageSummary` | [observation-usage.md](../reference/observation-usage.md) |
| `Unrecorded Observation` | — | デバッガが受信した観測データを run の記録に含められなかったことを示す、run 全体の欠損の記録。デバッガは tick ごとではなく理由と BuildId の組ごとに 1 件を事実の列に記録し、`Observation Loss` と同様に削除しない。プロジェクトと tick を特定できる欠損は `Observation Loss` として扱う | `UnrecordedObservation` | [recording.md](../reference/recording.md)「欠損の記録方針」 |

### C. Layer 1 の語

| 用語 | 日本語 | 定義 | 実装 | 権威 |
|---|---|---|---|---|
| `Execution Activity` | 実行活性 | デバッグ対象が各 tick でどの文を実行したかを、文ごとに 1 ビットで表す Layer 1 の事実。デバッガはこの記録を集計し、文ごとの最終実行 tick を示す断面を作る | `ExecutionActivityBuffer`（デバッグ対象） | [observation.md](../reference/observation.md)「Layer 1: Execution Activity（実行活性）」 |
| `Execution Activity Snapshot` | — | デバッグ対象が tick ごとに送信する、その tick で実行した文を示すビット列。デバッグ対象は送信のたびにビットをクリアするため、複数の tick にわたって値を累積しない | `ExecutionActivitySnapshot` | [protocol.md](../internals/protocol.md)「Tick 統合メッセージ」 |
| `Activity Diff` | — | デバッグ対象が 1 tick の間に実行した文の集合と、その tick の実時刻を含む不変のレコード。`Flight Recorder` のリングバッファの要素である | `ActivityDiff` | [observation-store.md](../internals/observation-store.md)「観測事実の保持と取り出し」 |
| `Baseline` | — | リングバッファの先頭の時点で、各文を最後に実行した tick の一覧。デバッガは破棄する `Activity Diff` をこの一覧に反映し、任意の tick の累積状態を復元する際に使う | `ProjectFlightRecorder` | [observation-store.md](../internals/observation-store.md)「観測事実の保持と取り出し」 |
| `Activity Tick History` | — | run、プロジェクト、tick の範囲を指定して `Flight Recorder` の保持範囲から読み取る Layer 1 の履歴。Layer 2 の `Trace Tick History` に対応する | `ActivityTickHistory` | [observation-store.md](../internals/observation-store.md)「各操作がどこから取り出すか」 |
| `Heatmap` | — | ソースコード上の色の濃淡で実行活性を示す機能。観測自体ではなく表示方法を指す用語であり、開発者は投影に使う部品の名前に接頭辞 `Heat` を付ける | `HeatRollup` | [observation.md](../reference/observation.md)「表示（Heatmap）」 |
| `Age` | 鮮度 | 文の最終実行から現在までに経過した tick 数。デバッガは実時刻ではなく tick の番号から計算する。開発者はこの語を型名には使わない | `HeatIntensity` | [observation.md](../reference/observation.md)「表示（Heatmap）」 |
| `Intensity` | — | デバッガが `Age` から求める表示色の濃さ。`Age` は最後にいつ実行したかを表し、`Intensity` はどの程度濃く表示するかを表す | `HeatIntensity` | [ui/overview.md](../reference/ui/overview.md)「全体レイアウト」 |

### D. Layer 2 の語

| 用語 | 日本語 | 定義 | 実装 | 権威 |
|---|---|---|---|---|
| `Trace` | — | Heatmap より細かい単位で観測した記録。Runtime Observation 全体の総称には使わない | — | [observation.md](../reference/observation.md)「Layer 2: Trace（詳細観測）」 |
| `Tracepoint` | — | 利用者が `Statement` に指定する詳細観測の設定。`Observation Set Row` の `trace` で記録の有効、無効を切り替える。`Current Observation Set` で記録が有効なら、デバッグ対象はその文の通過を記録する | `ObservationSetRow.Trace` | [observation.md](../reference/observation.md)「Tracepoint の制御」 |
| `TraceHit` | 通過 | `Tracepoint` の 1 回の通過を表す Layer 2 の最小レコード。`Trace Event` の一種であり、`StatementId`、最小限の実行コンテキスト、実時刻のほか、`Trace Value` を含むことがある | `TraceHitEntry` | [observation.md](../reference/observation.md)「Layer 2: Trace（詳細観測）」 |
| `Trace Event` | 出来事 | Layer 2 の `TraceHit` と `Wait Event` の総称。デバッグ対象は発生時に run 内の通し番号（seq）を付け、種類を問わず 1 つの列で送信する。発生順は時刻ではなく番号で表す。デバッグ対象は容量を超えた分を種類にかかわらず破棄し、`Source Loss` に数える | `TraceEventEntry`（デバッグ対象では `TraceEventRecord`） | [inspect-and-waitpoint.md](../internals/inspect-and-waitpoint.md)「wait 実行事実の記録境界」 |
| `Execution Node` | 節 | `Tracepoint` か `WaitPoint` があるメソッドの呼び出し 1 回をメソッドの節、その中の `Loop Iteration` 1 つを周の節と呼ぶ。各節の親は 1 つか、存在しない。デバッグ対象は初回送信時に run 内で一意の番号を節に付け、`TraceHit` と待機の出来事に発生時の節の番号を記録する | `ExecutionNodeEntry` | [observation.md](../reference/observation.md)「Execution Node（節）」 |
| `Loop Iteration` | 周 | デバッグ対象がループの先頭の文を実行してから、再びその文を実行するかループを抜けるまでの区間。デバッグ対象はメソッドの節ごとに先頭の文の実行回数を数える。周の節を作るのは、hit や待機が発生した周と、周の中から呼び出したメソッドに節がある周だけである | `ExecutionNodeEntry.Iteration` | [observation.md](../reference/observation.md)「ループの周」 |
| `runtime async` | — | .NET 11 以降で、状態機械を生成せずにランタイムが中断と再開を処理する async の実装。メソッドの実装フラグは Async である。計装処理はメソッドごとに方式を選び、状態機械を使う async と同じ構造の節の木を作る | — | [code-transformation.md](../internals/code-transformation.md)「コード変換方式」 |
| `Execution Tree` | 実行の木 | `Execution Node` の親子関係で構成する木の集合。デバッガは節の列を run ごとに 1 つの表に記録し、記録を読む側が親の番号をたどって木を構築する | `ExecutionNodeTable` | [observation.md](../reference/observation.md)「Execution Node（節）」 |
| `Trace Value` | — | `TraceHit` に対応する変数の値の観測結果。対象は `Locals` で決まり、宣言前の変数は含まない。Visual Studio の Locals と同様に、条件付きの代入を実行しなかった場合は、未代入の変数に既定値が表示されることがある | `TraceValueNode` | [observation-values.md](../reference/observation-values.md)「変数取得の2フェーズ設計」 |
| `VariableNode` | — | `Trace Value` を表す変数ツリーのノード。`Evaluation Status` を持ち、`TraceHit` の要約、`Watch Expression` の評価結果、`Inspect` の応答に共通する | Protocol と Observation では `VariableNode`、Instrumentation Domain では `TraceValueNode` | [observation-values.md](../reference/observation-values.md)「変数取得の2フェーズ設計」 |
| `Trace Value Expression` | — | `payload.Items[2].Name` のように、`StatementId` との組で値の位置を一意に指定する式。デバッグ対象は `Watch Expression` ではこの式を継続的に評価し、`Inspect` では 1 回だけ評価する | `CompiledTraceValueExpression` | [observation-values.md](../reference/observation-values.md)「Inspect の評価モデル（保証と非保証）」 |
| `Trace Value Extent` | 取り方 | `Inspect` の要求と `Watch Expression` で、式の値を取得する範囲を指定する設定。メンバーの階層の深さ、シーケンスの要素数、文字数を指定する。対象の値の指定、要素の選択、件数の集計は `Trace Value Expression` で行う | `TraceValueExtent` | [observation-values.md](../reference/observation-values.md)「Trace Value Extent（値を記録する範囲）」 |
| `Step Limit` | 歩数の上限 | デバッグ対象が `Trace Value Expression` の 1 回の評価で `System.Linq.Enumerable` に渡したシーケンスを列挙できる歩数の上限（`steps`）。上限を超えると評価は失敗する。`Inspect` の要求と `Watch Expression` では、結果の取得範囲を示す `Trace Value Extent` とは別に指定する | `TraceValueStepBudget` | [observation-values.md](../reference/observation-values.md)「式が実行するコード」 |
| `Evaluation Status` | — | 式の評価結果を示す状態。デバッグ対象は評価の成功（Ok）と評価不能を区別し、値が null の場合は Ok とする。Watch に限らず、すべての式に共通する用語である | `EvaluationStatus` | [observation-values.md](../reference/observation-values.md)「Inspect の評価モデル（保証と非保証）」 |
| `Locals` | — | デバッグ対象が `Statement` の通過時に取得する変数の集合。引数と `this` も含む。Transformation は PDB と IL から、文の直前で PDB のローカルスコープ内にあり、初回の代入がその文より前の変数を選ぶ。ラムダとローカル関数の本体では捕捉した変数だけが対象になる。Map は名前を、hit は値を保持する | `LocalsLocator` | [observation-values.md](../reference/observation-values.md)「変数取得の2フェーズ設計」 |
| `Capture Context` | — | デバッグ対象が `Locals` を取得した時点の実行コンテキスト。デバッグ対象は可能な範囲で `Inspect` の評価を開始するコンテキストの選択に使うが、所有スレッドを特定する根拠にはならない | `CaptureContextToken` | [inspect-and-waitpoint.md](../internals/inspect-and-waitpoint.md)「評価時刻・実行文脈の非対称性」 |
| `Latest Trace Value Snapshot` | — | デバッグ対象が文ごとに保持する、最後の `TraceHit` の `Locals` 全体を含むエントリ。デバッグ対象は各要素を実行中のオブジェクトへの参照として保持し、`Inspect` の評価に使う | `LatestTraceValueSnapshotCache` | [inspect-and-waitpoint.md](../internals/inspect-and-waitpoint.md)「atomic snapshot entry」 |
| `Trace Tick Record` | — | Layer 2 の 1 tick 分の不変レコード。番号順の `Trace Event` と `Source Loss` に加え、停止中の一覧や今のセットが変わった tick にはそれぞれ `Held`、`ObservationSetRef` を含む。デバッガは tick 単位でリングバッファに格納し、範囲外のレコードは、内容を保持範囲の起点の状態に反映してから破棄する | `TraceTickRecord` | [observation-store.md](../internals/observation-store.md)「観測事実の保持と取り出し」 |
| `Trace Tick History` | — | run、プロジェクト、tick の範囲を指定して `Flight Recorder` の保持範囲から読み取った `Trace Tick Record` の列。デバッガは返せなかった範囲を先頭と末尾の境界で示す | `TraceTickHistory` | [observation-store.md](../internals/observation-store.md)「各操作がどこから取り出すか」 |
| `Latest Recorded Value` | 最新記録値 | run、プロジェクト、`Statement` の組ごとに最後に受信した `TraceHit` の記録値を示す断面。Observation は hit から求めた現在値を保持し、UI ストアはその値をコピーする。記録値は文字列に変換済みで、実行中のオブジェクトへの参照ではない | `RecordedTraceValue`（差分は `LatestTraceValueChange`） | [ui/overview.md](../reference/ui/overview.md)「Values の意味論」 |
| `Latest Trace Status` | 値の答え | tick T の時点での `Statement` の値の取得状況。デバッガは「最終実行時の値を取得した」「取得しなかった」「取得したか分からない」「まだ実行していない」の 4 つを区別する。以前の実行で取得した値で代用しない | `LatestTraceStatus` | [observation-store.md](../internals/observation-store.md)「Recording の読み取り」 |
| `Trace Log` | — | Layer 2 の事実を `Execution Tree` の木構造または発生順の 1 列で表示する機能。Layer 1 の `Heatmap` に対応する | `TraceTreeProjection`、`TraceLogProjection` | [ui/trace-log.md](../reference/ui/trace-log.md) |
| `Timeline` | — | Layer 1 の `Activity Diff` を固定縮尺の tick 軸に並べる、`Heatmap` や `Trace Log` と同様の表示機能。UI は、関心のある run の活動量、関心のある場所のヒット、待機、欠損、Freeze、run の開始と終了を示すマーカー、保持範囲の境界を重ねて表示する | `TimelineProjection`、`TimelineViewport` | [ui/overview.md](../reference/ui/overview.md)「Timeline」 |
| `Observation Sets` | — | `Observation Configuration` の全 `Observation Set` の行の一覧。UI は関心のある run の `Binding Report` と `Applied Report`、`Observation Configuration File` の保存状態も示す。`Unbound` はこの一覧だけに表示し、意図は run がなくても表示する | `ObservationSetsProjection` | [ui/overview.md](../reference/ui/overview.md)「全体レイアウト」 |
| `Watch Expression` | — | `TraceHit` ごとに `Trace Value Expression` を評価する継続観測の設定。`Observation Set Row` は式をキーに設定を登録順で保持する。`Trace Value Extent` と `Step Limit` は省略できる。デバッグ対象は値の記録が無効な行の式を評価せず、`Tracepoint` の通過時だけ値を取得する | `WatchExpression` | [observation-values.md](../reference/observation-values.md)「Watch Expression による変数展開」 |

### E. 観測設定（Observation Configuration）

| 用語 | 日本語 | 定義 | 実装 | 権威 |
|---|---|---|---|---|
| `Observation Configuration` | 観測設定 | デバッガが受理した現在の意図。`Observation Set` の集合、今のセット、プロジェクトごとの `Screenshot` から成る。デバッガは正本をメモリに保持し、プロジェクトの登録時に自動適用する。変更は利用者と AI エージェントの命令に限り、変更のたびに `Observation Configuration File` に書き込む | `ObservationConfigurationRegistry` | [configuration-persistence.md](../internals/configuration-persistence.md)「観測設定の適用モデル」 |
| `Observation Configuration File` | 観測設定ファイル | `Observation Configuration` を永続化する厳密な JSON 形式のファイル。デバッガは `Observation Set` ごとに 1 ファイル（`.rtd/config/observation/sets/<id>.json`）を使い、変更のたびに書き込み、起動時に読み取る。停止中は利用者や AI エージェントが直接編集できる | `ObservationConfigurationPersistence`、`ObservationConfigurationFileSerializer`（状態は `ObservationConfigurationPersistenceState`） | [configuration-persistence.md](../internals/configuration-persistence.md)「観測設定の SoT と永続化」 |
| `Revision` | — | `Observation Configuration` 全体で単調増加する 1 つの版番号。記録を読む側は、受理結果、`Binding Report`、`Applied Report`、変更イベントに含まれる版番号で設定の新旧を判定する | `ObservationConfigurationSnapshot.Revision` | [configuration-persistence.md](../internals/configuration-persistence.md)「観測設定の適用モデル」 |
| `Acceptance Result` | 受理結果 | デバッガが観測設定の操作に対して同期的に返す結果。入力の検証結果と行ごとの理由、接続中の全ビルドの `Binding Report`、`Revision` を含む | `ObservationConfigurationAcceptance` | [configuration-persistence.md](../internals/configuration-persistence.md)「観測設定の適用モデル」 |
| `Observation Configuration Message` | — | デバッガが `Observation Configuration` の 1 つの版から生成し、プロセスごとに 1 通送信するメッセージ。`Revision` と、プロジェクトのビルドごとの `Tracepoint` の有効状態、`Watch Expression`、`WaitPoint` を含む。デバッグ対象は設定全体を置き換え、内容が空なら設定を解除する | `ObservationConfigurationMessage` | [configuration-persistence.md](../internals/configuration-persistence.md)「観測設定の適用モデル」 |
| `Applied Report` | 適用の報告 | デバッグ対象が `Observation Configuration Message` の適用後にビルドごとに非同期で返す報告。適用した `Revision`、適用時の tick 番号、`Watch Expression` ごとの受理または拒否を示す。利用者や AI エージェントが報告を読み取った後に実行を開始した文を、デバッグ対象はその `Revision` 以降の設定で観測する | `ObservationConfigurationAppliedReport` | [configuration-persistence.md](../internals/configuration-persistence.md)「観測設定の適用モデル」 |
| `Observation Set` | 観測セット | 観測設定を名前でまとめた全体置換の単位。各セットは ID、名前、注記、`Observation Set Row` の列を持つ。有効なセットは `Current Observation Set` の 1 つだけである。`default` は常に存在し、構造はほかのセットと同じである | `ObservationSet` | [configuration-persistence.md](../internals/configuration-persistence.md)「観測設定の適用モデル」 |
| `Current Observation Set` | 今のセット | すべての画面と AI エージェントで共有する、デバッガで唯一有効な `Observation Set`。デバッガはこのセットの行だけを判定し、デバッグ対象に送信する。初期値は `default` で、今のセットを削除すると `default` に戻る。デバッガは切り替え時の ID と名前を `ObservationSetRef` として観測事実に含める | `AcceptedObservationConfiguration.CurrentSetId` | [configuration-persistence.md](../internals/configuration-persistence.md)「観測設定の適用モデル」 |
| `Observation Set Row` | 観測セットの行 | `Observation Set` 内で `ProjectStableKey` と `StatementId` により 1 つの `Statement` を指定する行。注記と `Statement Anchor` のほか、任意で値の記録と待機時間を持つ。有効、無効を切り替えられるのは値の記録だけで、値の記録には `Watch Expression` の列も含む | `ObservationSetRow` | [configuration-persistence.md](../internals/configuration-persistence.md)「観測設定の適用モデル」 |
| `Statement Anchor` | 文の手がかり | 各 `Observation Set Row` に必須の照合情報。デバッガは行の設定時の文と現在のビルドで同じ `StatementId` を持つ文を、ファイル、メソッド名、文のテキスト、同じテキストの出現順で照合する。一致しない場合は `Unbound` と判定する | `StatementAnchor`、`StatementAnchorTable` | [configuration-persistence.md](../internals/configuration-persistence.md)「観測設定の適用モデル」 |
| `Unbound` | — | 現在のビルドに `StatementId` がないか、`Statement Anchor` が一致せず、デバッガが `Observation Set Row` をビルドに対応付けられない状態。コードの編集で通常起こり得るため、デバッガは異常とは扱わず、行ごとに判定して必ず報告する | `ObservationConfigurationEntryBindingStatus` | [configuration-persistence.md](../internals/configuration-persistence.md)「観測設定の適用モデル」 |
| `Binding Report` | — | デバッガがプロジェクトとビルドの組ごとに `Current Observation Set` の各行を対応付けた結果。`Watch Expression` は式ごとに判定する。結果は Bound、Unbound、Invalid のいずれかで、Bound は送信データを生成できたことだけを示す。`Screenshot` の結果は `Screenshot Coverage` で示す | `ObservationConfigurationBindingReport` | [configuration-persistence.md](../internals/configuration-persistence.md)「観測設定の適用モデル」 |

### E'. 外部観測（Screenshot）

| 用語 | 日本語 | 定義 | 実装 | 権威 |
|---|---|---|---|---|
| `Screenshot` | スクリーンショット | プロジェクトを実行する run の画面を撮影する外部観測の設定。`Observation Set` に属さず、プロジェクトごとに 1 つ設定する。デバッガは run ごとに 1 画面を撮影する。対象の種類（`Screenshot Target`）と `Window Selector` を持つ。**`ProjectStableKey` は撮影対象の run を指定し、コード内の位置は指定しない** | `ScreenshotEntry` | [recording.md](../reference/recording.md)「外部観測: Screenshot」 |
| `Screenshot Target` | 対象の種類 | `Screenshot` の撮影対象の 3 分類。既定の `process` ではデバッガが run のプロセス自身のトップレベルウィンドウを自動で特定する。`window` では `Window Selector` に一致するウィンドウを、`desktop` ではモニタ全体を撮影する | `ScreenshotTarget` | [recording.md](../reference/recording.md)「外部観測: Screenshot」 |
| `Window Selector` | ウィンドウの指定子 | タイトルの部分一致と任意のプロセス名でウィンドウを指定する、永続化可能な条件。ウィンドウハンドルは起動ごとに変わるため、デバッガは条件に合うウィンドウを定期的に検索し、見つからなければ Unbound と判定する | `WindowSelector` | [recording.md](../reference/recording.md)「外部観測: Screenshot」 |
| `Screenshot Frame` | — | デバッガが画面の変化した tick に記録する 1 枚分のデータ。tick、実時刻、縮小済みの画像、サムネイルを含む。デバッガは `Screenshot Coverage` の撮影区間内に限り、T 以前の最新の `Screenshot Frame` を tick T の画面として扱う（as-of） | `ScreenshotFrame` | [observation-store.md](../internals/observation-store.md)「観測事実の保持と取り出し」 |
| `Screenshot Coverage` | 撮影状態 | run とプロジェクトの組ごとの `Screenshot` の現在の状態と、開始と停止の履歴。状態は撮影中、Unbound、最小化中、Invalid のいずれかで、設定がなければ状態もない。UI は `Held` と同様に状態をコピーする。デバッガは撮影区間の境界で as-of の適用範囲を定め、画面に変化がない場合と撮影していない場合を区別する | `ScreenshotCoverage` | [observation-store.md](../internals/observation-store.md)「観測事実の保持と取り出し」 |
| `Screenshot History` | — | run と tick の範囲を指定して保持範囲から読み取る `Screenshot Frame` の列と `Screenshot Coverage` の行。外部観測で `Trace Tick History` に対応する履歴である | `ScreenshotHistory` | [observation-store.md](../internals/observation-store.md)「各操作がどこから取り出すか」 |

### F. 実行制御（WaitPoint）

| 用語 | 日本語 | 定義 | 実装 | 権威 |
|---|---|---|---|---|
| `WaitPoint` | — | `Statement` ごとに実行速度を制御する設定。デバッグ対象はその文を通過したスレッドだけを指定時間停止し、プロセス全体は停止しない。利用者は `Tracepoint` とは独立に `Observation Set Row` の `wait` で待機時間を指定する。設定の有無だけを区別し、有効、無効の切り替えはない | `ObservationSetRow.Wait` | [execution-control.md](../reference/execution-control.md)「実行制御」 |
| `Wait` | — | `WaitPoint` でスレッドが停止する時間。低速での実行から無期限の停止までを連続値で表す | `ObservationSetRow.Wait`（契約は `ObservationSetRow.IsValidWait`） | [execution-control.md](../reference/execution-control.md)「実行制御」 |
| `Release Gate` | — | デバッグ対象が `WaitPoint` の各エントリの有効期間ごとに 1 つ用意する、待機中のスレッドを解放する仕組み。デバッグ対象は一度開いたゲートを閉じず、再度有効にするときは新しいゲートを使う | `WaitPointGateController` | [inspect-and-waitpoint.md](../internals/inspect-and-waitpoint.md)「release gate の不変条件」 |
| `Wait Event` | wait イベント | `WaitPoint` での待機の開始と終了を示す `Trace Event`。デバッグ対象は期限の有無を問わず、waitStart に待機時間の上限を、waitEnd に終了理由と実際の待機時間を記録する。デバッガは終了の記録から `Waited Statement` を求める | `WaitStartEntry`、`WaitEndEntry` | [inspect-and-waitpoint.md](../internals/inspect-and-waitpoint.md)「wait 実行事実の記録境界」 |
| `Held` | 停止中 | 期限の有無を問わず `WaitPoint` のゲートでスレッドが停止中の `Statement` の状態。デバッグ対象は各スレッドの停止時刻、待機時間の上限、開始番号、節を一覧で送る。Observation は一覧を現在値と `Observation Snapshot` の累積値として保持し、run 終了時と再接続時にはすべて解放済みとする。UI は一覧をコピーする | `HeldStatement`、`HeldThread` | [ui/overview.md](../reference/ui/overview.md)「held（WaitPoint で停止中）の表示」 |
| `Waited Statement` | 最後の待機 | `Held` と対になる、各 `Statement` で最後に終了した待機の記録。期限の有無を問わず、tick、実際の待機時間、スレッド、終了時刻を含む。Observation は終了の `Wait Event` から文ごとの現在値を求め、最終ヒットと同様に保持する。UI はこの値をコピーする | `WaitedStatement` | [ui/overview.md](../reference/ui/overview.md)「held（WaitPoint で停止中）の表示」 |

### G. 命令と報告（Command / Notice）

| 用語 | 日本語 | 定義 | 実装 | 権威 |
|---|---|---|---|---|
| `Command` | 命令 | `Inspect` や `Freeze` のように、要求時に 1 回だけ実行する操作。冪等な宣言である観測設定には含めない。`Control API` と UI は `DebuggerHost` に定義した 1 つの契約に従って操作を提供する | `IDebuggerRequests`。UI は同じ契約に含む観測設定の編集と命令をメソッド名で区別する | [configuration.md](../reference/configuration.md)「観測設定の正本と変更の経路」 |
| `Inspect` | — | デバッグ対象が `StatementId` と `Trace Value Expression` で指定した値を 1 回だけ評価して展開する操作。利用者や AI エージェントは継続的な監視ではなく、`Watch Expression` を作成するために値の構造を調べる目的で使う | `InspectRequestMessage`、`InspectResponse` | [observation-values.md](../reference/observation-values.md)「Inspect の評価モデル（保証と非保証）」 |
| `Freeze` | — | デバッガが `Flight Recorder` の保持範囲の内容を `Recording` として保存する 1 回限りの操作。デバッガはデータをコピーするだけで、記録もデバッグ対象も停止しない | `FlightRecorderFreezeService` | [recording.md](../reference/recording.md)「フライトレコーダー」 |
| `Notice` | — | デバッガが操作や登録の要求を拒否したこと、または tick に対応しない RealtimeDebugger 内部の不整合（`InternalInconsistency`）を知らせる記録。デバッガ自身の報告であり、観測事実の解釈に影響する記録の欠損は含めない。デバッガは稼働中だけ件数に上限を設けて保持し、`Recording` には含めない | `Notice`、`NoticeKind`。読み取りには `DebuggerHost.GetNotices()`、イベント `NoticeReported`、`GET /api/notices` を使う | [ui/problems.md](../reference/ui/problems.md)「問題の表示」 |
| `Problem Kind` | 問題の種類（ランプ・事実の列・ベル） | 問題が表す事実に基づく分類。デバッガは種類ごとに正本の保存先と保持期間を決める。**ランプ**は条件が変わると解消する現在の環境や状態、**事実の列**は削除しない記録の内容、**ベル**はデバッガが要求を拒否した出来事（`Notice`）を表す。表示方法は問題の種類とは別に分類する | 専用の型はなく、投影と読み取りインターフェースを区別する。通知バーには `data-notice` を使う | [ui/problems.md](../reference/ui/problems.md)「問題の表示」 |
| `Control API` | 制御 API | AI エージェント、CLI、UI ホストがデバッガを呼び出す HTTP インターフェース。デバッガは `DebuggerHost` と同じ契約で、観測設定の読み書き、`Command`、run の一覧、ライブの記録の読み取り、文の検索、`Notice` の読み取りを提供する。要求の向きは `Control Channel` と逆である | `Observation/Public/ControlApi/` | [ai-integration.md](../reference/ai-integration.md)「AIエージェント連携」 |
| `Access Token` | — | デバッガが起動ごとに生成し、利用者のプロファイル配下のファイルに保存する秘密の値。UI と `Control API` はこの値を知る接続元だけを許可する。ブラウザは開いた URL の値を cookie に保存し、プログラムはファイルから値を読み取って `Authorization: Bearer` で送信する。デバッグ対象用エンドポイントはこの値を要求しない | `AccessToken`、`DebuggerHost.AccessToken` | [threat-model-details.md](../security/threat-model-details.md)「Access Token」 |
| `External Shape` | 外へ出す形 | AI エージェントやツールの開発者が項目名で読み取る JSON の形式。対象は `Control API` の要求と応答、観測設定や Access Token を含む `.rtd/` のファイル、`Instrumentation Map` である。通信の Protocol と C# の公開 API は含まない。開発者は項目と値の意味を該当する型の XML ドキュメントだけに書く | `ExternalShapeAttribute`（`src/Governance/`） | [coding-standards.md](../development/coding-standards.md)「コメント方針」 |

### H. 履歴と保全

| 用語 | 日本語 | 定義 | 実装 | 権威 |
|---|---|---|---|---|
| `Flight Recorder` | — | デバッガが tick をキーに両層の履歴を常時保持し、`Freeze` で `Recording` として保存するための基盤。Layer 1 が保持範囲を決め、Layer 2 も同じ範囲を使う | `ProjectFlightRecorder` | [observation-store.md](../internals/observation-store.md)「観測事実の保持と取り出し」 |
| `Flight Recorder History` | — | デバッガが `Freeze` の入力に使う、両層の履歴の不変のコピー。同じ時点の `Baseline`、`Activity Diff`、`Trace Tick Record` を含む | `FlightRecorderHistory` | [observation-store.md](../internals/observation-store.md)「観測事実の保持と取り出し」 |
| `Recording` | — | デバッガが `Freeze` で保存する、単体で閲覧できる記録。セッションが終了しても残る。AI エージェントはファイルを直接読み取り、UI は同じ内容を `Opened Recording` として読み取る | `IRecordingStore` | [recording.md](../reference/recording.md)「フライトレコーダー」 |
| `Opened Recording` | 開いた Recording | Observation が読み取り専用の履歴として読み込んだ `Recording`。読み取り側は `OpenedRecordingLease` で借用し、ライブの `Flight Recorder` と同じインターフェースを使う。ソースと Map は記録内の `Build Snapshot` から取得する。同時に読み込める数の上限は `OpenedRecordingLimit` である | `OpenedRecording`、`OpenedRecordingLease`（読み込みは `RecordingReadService`） | [observation-store.md](../internals/observation-store.md)「Recording の読み取り」 |
| `Observation Snapshot` | 観測断面 | tick T 時点の両層の累積状態と T のレコード。累積状態は、Layer 1 では文ごとの最終ヒット、Layer 2 では文ごとの最新記録値と `Held` である。Observation は `Baseline` に順に記録を反映して観測断面を作り、UI はそのコピーを `Snapshot` として保持する | `ObservationSnapshot`（文ごとの最新記録値は `RecordedTraceValue`） | [observation-store.md](../internals/observation-store.md)「Recording の読み取り」 |
| `Checkpoint` | チェックポイント | シーク用に `Flight Recorder` から導く tick C での両層の累積状態。デバッガは run とプロジェクトの組ごとに一定間隔で保持し、T 以前の最新の `Checkpoint`（なければ `Baseline`）から T まで記録を順に反映して `Observation Snapshot` を作る。保持範囲を外れたら破棄し、記録形式には含めない | 集約内部の `FlightRecorderCheckpoint`。間隔は `DebuggerHostOptions.FlightRecorderCheckpointIntervalTicks` | [observation-store.md](../internals/observation-store.md)「Recording の読み取り」 |
| `Session` | — | `DebuggerHost` の 1 回の起動。デバッガは起動のたびに `.rtd/session/` の内容を書き直すため、`Recording` とは異なり、このフォルダの記録は次のセッションには残らない | `SessionFileLayout` | [configuration-persistence.md](../internals/configuration-persistence.md)「`.rtd/` ディレクトリ」 |
| `Execution Facts as Text` | — | 観測事実を `.rtd/session/` に JSONL 形式で出力する基盤。デバッガだけが観測事実を書き込み、AI エージェントが読み取る | `ExecutionActivitySessionWriter` | [configuration-persistence.md](../internals/configuration-persistence.md)「`.rtd/` ディレクトリ」 |

### I. 通信（Protocol）

| 用語 | 日本語 | 定義 | 実装 | 権威 |
|---|---|---|---|---|
| `Observation Channel` | — | デバッグ対象がデバッガに登録情報、tick、受理通知を送信する論理チャネル | `WebSocketObservationChannel` | [protocol.md](../internals/protocol.md)「通信プロトコル」 |
| `Control Channel` | 制御チャネル | デバッガがデバッグ対象に観測設定を送信する論理チャネル | 概念名のみ。デバッガは `Observation Configuration Message` を送信する | [protocol.md](../internals/protocol.md)「通信プロトコル」 |
| `Protocol Message` | — | デバッガとデバッグ対象の間で送受信する `XxxMessage` の総称。トランスポート層は個々の型を区別せず、この共通の型だけを扱う | `IProtocolMessage` | [module-structure.md](../development/module-structure.md)「Protocol（共有基盤）」 |
| `Envelope Codec` | — | `Protocol Message` と通信形式を相互に変換する仕組み。通信形式に依存する処理は Protocol 内だけに実装する | `IEnvelopeCodec` | [protocol.md](../internals/protocol.md)「データシリアライゼーション」 |
| `Envelope` | — | すべての種類の `Protocol Message` を格納できる protobuf の内部形式。コーデックの外部には公開しない | `ProtobufEnvelopeCodec` | [protocol.md](../internals/protocol.md)「データシリアライゼーション」 |

### J. Debugger UI

| 用語 | 日本語 | 定義 | 実装 | 権威 |
|---|---|---|---|---|
| `Observation State Store` | 観測状態ストア | ペインがデバッガの状態を読み取る唯一のインターフェース。ペインと `Focus` は、ストア内部の `Shared Observation State` とタブ（circuit）ごとの部分を区別しない。ストアはタブごとに `Opened Recording` の断面と借用情報、LIVE で固定した断面を保持する。表示用の集計結果は保持しない | `IObservationState`、タブごとの `ObservationStateStore` | [ui-internals.md](../internals/ui-internals.md)「観測状態ストアの中身」 |
| `Shared Observation State` | 観測状態ストアの共有の部分 | デバッガのプロセスごとに 1 つある `DebuggerHost` の購読アダプタ。全視点に共通するライブの断面、観測設定、`Notice`、`Recording` 一覧のコピーを保持し、履歴の読み取り機能を提供する。`Opened Recording` を開く機能はストアの視点ごとの部分にだけ公開する | `SharedObservationState`。視点ごとの部分は `ISharedObservationState` に依存する | [module-structure.md](../development/module-structure.md)「UI（デバッガ UI）」 |
| `Viewpoint` | 視点 | 利用者が事実を閲覧する単位で、ブラウザのタブ（circuit）1 つに対応する。各視点は `Focus` と `Pane Arrangement` を 1 つずつ持ち、事実と意図は全視点で共有する。AI エージェントは視点を持たず、呼び出しごとに run、文、tick を指定する | `FocusState`（circuit のスコープ） | [conceptual-model-view.md](conceptual-model-view.md)「6. 視点と関心」 |
| `Focus` | 関心 | 視点ごとの表示対象。参照先、run、場所、実行の木の位置を示す任意の節または hit、tick から成る。場所はプロジェクト、ファイル、メソッド、文の階層のうち、選択した最も深い階層の項目である。全ペインが `Focus` の変更を購読し、ペインが行う変更の通知だけで連動する | `FocusState` | [ui/overview.md](../reference/ui/overview.md)「関心（FocusState）と連動規約」 |
| `Live` / `Recording` mode | LIVE（モード） | `Focus` の参照先を指定するモード。UI は `Live` では実行中の run の記録として、現在の `Session` の `Flight Recorder` と最新の断面を参照する。`Recording` では `Focus` が指定する `Opened Recording` を参照する。時間軸上の位置はモードとは独立に決まる | `FocusState`（`FocusMode`） | [ui/overview.md](../reference/ui/overview.md)「関心（FocusState）と連動規約」 |
| `Latest` / `Pinned` | 最新 / 固定 | `Focus` の時間軸上の位置。最新は LIVE では最新の tick、Recording では記録の末尾を常に指す。固定は参照先の保持範囲内の 1 つの tick を指す。利用者はどちらの参照先でも最新と固定を選べる。時刻を持つ hit や tick を選択すると固定になる | `FocusState`（`TickSeq`） | [ui/overview.md](../reference/ui/overview.md)「関心（FocusState）と連動規約」 |
| `Projection` | 投影 | `Observation State Store` と `Focus` からペインの表示内容を求める静的な純関数。表示単位の決定、集計、フィルタリングはすべてこの関数で行う | `*Projection` | [ui-internals.md](../internals/ui-internals.md)「設計原則（骨格）」 |
| `Pane` | ペイン | 描画と関心の変更を行う表示単位。各ペインはストアと `Focus` を読み取り、`Projection` を呼び出す | `*Pane` | [coding-standards-ui.md](../development/coding-standards-ui.md)「コンポーネントの責務境界」 |
| `Part` | 部品 | ペイン内で使う、パラメータに従って動作するコンポーネント。部品はストアを読み取らない。機能ごとのフォルダにある行やツリーの部品と、複数の機能で共有する末端の部品（ボタン、バッジ、入力欄、通知バー）がある | `*View`、`*Row` などと、`Components/Shared/` の `ToolButton`、`IconButton`、`Badge`、`TextInput`、`NoticeBar` | [coding-standards-ui.md](../development/coding-standards-ui.md)「コンポーネントの責務境界」 |
| `Layout` | ウィンドウの外枠 | ペインを配置するウィンドウの外枠。UI は上部のツールバーと下部のステータスバーの間に `Pane Arrangement` を表示する。外枠は現在のサイズ、折りたたみ、最大化の状態を保持し、ストアや関心は保持しない | `Components/Layout/` | [coding-standards-ui.md](../development/coding-standards-ui.md)「フォルダと命名」 |
| `Snapshot` | 断面 | UI ストアが保持する Observation の現在値のコピー。UI ストアは tick ごとに断面を更新し、run の終了後も保持する | `RunProjectState` | [observation-store.md](../internals/observation-store.md)「観測事実の保持と取り出し」 |
| `Read Port` | 読み取りインターフェース | ストアが UI に断面と履歴を提供するインターフェース。ライブと `Opened Recording` は、run の一覧の取得、検索、両層の履歴への問い合わせに同じ形式を使う。UI は関心のモードに応じて参照先を選び、履歴を複製しない | `IObservationState`。run の共通インターフェースは `IObservationRuns`、Recording 側の実装は `OpenedRecordingState` | [observation-store.md](../internals/observation-store.md)「各操作がどこから取り出すか」 |
| `Request Adapter` | 要求アダプタ | ペインから `DebuggerHost` への要求を中継する唯一の経路。事実を受信する唯一の経路である購読アダプタと対になる。`Command` と `Observation Configuration` の行または `Screenshot` 単位の編集を 1 つのインターフェースにまとめる。ペインは応答を事実とは扱わず、ローカルな状態としてのみ保持する | `IDebuggerRequests`、`DebuggerRequestAdapter` | [module-structure.md](../development/module-structure.md)「UI（デバッガ UI）」 |
| `Copy` | コピー | UI ストアが観測スレッドのコールバックから戻る前に、Observation の値を断面にコピーすること。UI ストアはコールバックの終了後に Observation への参照を保持しない | `ObservationStateStore` | [module-structure.md](../development/module-structure.md)「UI（デバッガ UI）」 |
| `Focus Policy` | — | run への追従、シーク、URL、関心の節と hit に関する規則。UI はストアや `Focus` の変更に応じて `Focus` を更新し、`Focus` に従って視点ごとのストアに断面を保存するか URL に `Focus` を反映する。規則は `Projection` に定義し、描画しないペインがタブごとに各規則を 1 つずつ実行する | `RunFollowPolicy`、`SeekPolicy`、`FocusUrlPolicy`、`FocusNodePolicy` | [ui/overview.md](../reference/ui/overview.md)「システム起因の関心遷移」 |
| `Focus Link` | 関心の URL | タブの URL のクエリに反映した `Focus` のコピーであり、ストアではない。項目は ui/overview.md の表に示し、ファイルは相対パスで指定する。利用者が別のタブで URL を開くかページを再読み込みすると、UI は同じ場所を表示する。Control API の文の検索も、その文を開く Focus Link を返す | `FocusLink`、`FocusUrlPolicyPane` | [ui/overview.md](../reference/ui/overview.md)「関心と URL」 |
| `Pane Arrangement` | ペインの並び | 名前と枠の木で表す配置の宣言。枠は行か列への分割または 1 ペインを表す。利用者は視点ごとに組み込みのコード中心（`code`）かトレース中心（`trace`）を選ぶ。スロットとペインの対応は別の `PaneCatalog` にある。複数の視点を画面に配置するワークスペースとは異なる（未実装: [B282](../development/backlog.tsv)） | `PaneArrangement` | [ui-internals.md](../internals/ui-internals.md)「マルチウィンドウへの拡張方針」 |
| `Object Operation` | 対象の操作 | 画面上の文、設定した項目、まとまり、場所、値、出来事に対する操作の一覧と、その実行を扱う機能。UI は視点ごとにこの機能を 1 つ持つ。操作は対象ごとに決まるため、同じ対象ならどのペインから開いても一覧は同じである | `ObjectOperations` | [ui/operations.md](../reference/ui/operations.md)「操作メニューの表示」 |
| `Scope Tree` | — | 関心と実行活性に基づいて、ファイル、メソッド、文の階層を表示する投影 | `ScopeTreeProjection` | [ui/overview.md](../reference/ui/overview.md)「全体レイアウト」 |
| `Inline Value` | — | UI がソースコードの行に重ねて表示する Layer 2 の `Latest Recorded Value` | `InlineValue` | [ui/overview.md](../reference/ui/overview.md)「Layer 2 の重ね描き（インライン最新値）」 |
| `Plugin Track` | プラグインのトラック | `Plugin` の観測事実を `Timeline` に表示するトラック。表示形式は `Screenshot` で使うサムネイル型、マーカー型、数値グラフ型の 3 つに限る | `ScreenshotTrack`（最初の例） | [ui/overview.md](../reference/ui/overview.md)「プラグインの拡張点」 |
| `Screen` | 画面 | 右列下段のペイン。UI は参照先や時間軸上の位置にかかわらず、関心のある tick の `Plugin` の観測事実を表示し、シークに合わせて更新する。`Screenshot` の場合はその時点の画像 1 枚を表示する（as-of） | `ScreenshotPane` が最初の例。スロットは `PaneSlot.Screen` | [ui/overview.md](../reference/ui/overview.md)「プラグインの拡張点」 |

### K. 境界（Boundary Context）

`Boundary Context` は用語を分類するための語である。開発者はランタイムやドメインの型名に `XxxContext` を使わない。接頭辞や接尾辞を付けない語の意味はすべての境界で統一し、境界による違いは接頭辞や接尾辞で表す。名前の形式は [coding-standards.md](../development/coding-standards.md)「命名規則」に従う。

| Boundary Context | 日本語 | 責務 | 現行プロジェクト |
|---|---|---|---|
| `Observation` | 観測側 | デバッガで観測事実を受信して保持し、観測設定を適用する | `RealtimeDebugger.Observation` |
| `Instrumentation` | 計装側 | デバッグ対象で計装コードを実行し、観測データの送信とスレッドの待機を処理する | `RealtimeDebugger.Instrumentation` |
| `Protocol` | 共有契約 | 通信の契約を `Messages/` に、ファイルの契約を `InstrumentationMap/` に定義する。通信プロトコルだけを指す語ではない | `RealtimeDebugger.Protocol` |
| `Transformation` | コード変換 | コンパイル済みのアセンブリ（DLL と PDB）を対象に、IL を書き換えて計装用のプローブを挿入する。`Instrumentation Map` と `Build Snapshot` を生成する | `RealtimeDebugger.Transformation` |
| `Debugger UI` | デバッガ UI | 観測事実を投影し、利用者による関心の操作を処理する | `RealtimeDebugger.UI`（RCL）と `src/Hosts/` の `RealtimeDebugger.Hosts.App`。後者は Blazor Server で UI をブラウザに配信するホストである |

開発者は、文脈に応じて `Project` を表す名前を次のように使い分ける。

| 文脈 | 推奨語 |
|---|---|
| デバッガ側の観測単位 | `ObservedProject` |
| デバッグ対象で計装済みのプロジェクトを表す生成型 | `ProjectRuntimeInstance`。基底型は `ProjectRuntimeInstanceBase`、Domain の状態は `ProjectRuntimeState`、集約は `ProjectRuntimeRepository` である |
| ソースコードまたはビルド | `Source Project`、`Instrumented Project` |

---

## 用語を足すときの確認

- 執筆者は、追加する語が概念を表すか確認する。実装の部品名は用語集には含めず、コードの XML ドキュメントで説明する
- 執筆者は 5 列すべてに記入する。実装がなければ「未実装」と書く。詳細を定める文書に日本語の呼び名がなければ、日本語の列に「—」と書く
- 執筆者は、詳細を定める文書がすでに日本語で説明している概念に、別の英語名を付けていないか確認する
- 執筆者は、用語が意図、事実、命令のどれに当たり、Layer 1、Layer 2、外部観測のどれに属するか確認する。対になる語があれば、同じ段階に分類する
- 執筆者は、定義に日付、作業の番号、数値、API 名が含まれていないか確認する
- 執筆者は、用語の定義が `ObservedProcess -> ObservedProject` の階層と矛盾しないか確認する
