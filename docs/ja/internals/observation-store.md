# 観測事実の保持の設計

## 観測事実の保持と取り出し（Layer 1 / Layer 2）

この文書は、デバッグ対象とデバッガが観測事実をどこにどれだけ保持し、UI と AI エージェントがどのように読み取るかを定める。

デバッガの Observation は、デバッグ対象から受信した観測事実をメモリに保持する。デバッガは AI エージェントがライブの記録を読めるように、観測事実を session のファイルに出力する。UI の観測状態ストア（以下、UI ストア）は表示用の断面を保持する。デバッガは Freeze の実行時に履歴を Recording として保存する。

**Observation の Flight Recorder は、tick をキーとする履歴を両層に共通の保持範囲で管理する**。UI、Freeze の処理、AI エージェントは、それぞれの読み取りインターフェースから履歴を取得する。

**Observation は現在値の正本を保持する**。現在値には累積値、観測事実から求めた状態、観測の意図、判定結果、`Notice` が含まれる。

- **現在値のコピー**: UI ストアは不変の値への参照を保持し、密配列についてはコピーに tick ごとの差分を適用する。レンダラーはロックを取得せずに断面を読み取る。tick をキーとする履歴をメモリに保持するのは Observation だけであり、UI はストアの読み取りインターフェースを使って履歴を参照する。
- **累積状態の計算**: Observation は出来事から状態を計算する処理を 1 つの関数に実装する。LIVE では tick ごとの差分を反映し、シーク時には同じ関数でチェックポイントから指定の tick までの出来事を反映する。UI は出来事から独自に累積状態を計算しない。

### 各モジュールが保持するデータと量

次の表は、観測事実の種類ごとに、デバッグ対象とデバッガが保持するデータとファイルへの出力内容を示す。AI エージェントは `.rtd/session/` からライブの記録を読み取る。デバッガは Freeze で作成した Recording を `.rtd/recordings/` に保存する。

| 事実 | デバッグ対象 | Observation（メモリ） | session のファイル | UI ストア（観測状態ストア） | Recording |
|---|---|---|---|---|---|
| **Layer 1 の累積**（文ごとの最終実行 tick） | その tick で実行した文をビット列で送信 | `ObservedProject` の密配列に run の存続中は現在値だけを保持 | `execution-activity.jsonl` に 1 秒間隔で更新をまとめ、最新の 1 時点だけを出力 | 密配列のコピーを保持し、tick ごとの差分を要素単位で反映 | timeline の Baseline として同梱 |
| **Layer 1 の履歴**（tick ごとの Activity Diff） | 保持しない | Flight Recorder のリングバッファに `FlightRecorderRingTicks` とメモリ上限の範囲で保持 | 出力しない | 保持せず、Timeline が読み取りインターフェースから表示範囲の tick の履歴を取得 | `execution-timeline.jsonl` に保持範囲の履歴をコピー |
| **Layer 2 のレコード**（tick ごとの hit と値ツリー、待機の開始と終了、変化した tick の held、Source Loss） | `TraceEventBuffer` に種類を問わず 1 回の送信処理あたり 4,096 件まで格納 | Flight Recorder のリングバッファに `Trace Tick Record` として、Layer 1 の保持範囲と Layer 2 のメモリ上限の範囲で保持 | `trace-log/ticks-*.jsonl` に値を文字列に変換して出力し、書き込み処理での欠損を `lost` 行に記録 | 保持せず、Trace Log が読み取りインターフェースから表示範囲の tick の履歴を取得 | `trace-log.jsonl` に保持範囲から取得したレコード（Capture）をシリアライズ |
| **Execution Node**（hit と待機の出来事が番号で参照する節） | 出来事の節から親をたどり、現在の再送区間で未送信の節を tick に含める | run ごとに 1 つの `ExecutionNodeTable` で節の番号に節と最終受信 tick を対応付け、件数に上限を設定 | `runs/<run>/execution-nodes/ticks-*.jsonl` に trace-log と同じ分割方法と保持数で出力 | 保持せず、読み取りインターフェースから表を参照 | `runs/<run>/execution-nodes.jsonl` に、範囲内の出来事と起点で停止中のスレッドが参照する節をすべての祖先とともに記録 |
| **Layer 2 の最新記録値**（文ごとの最後の hit の値ツリー） | `LatestTraceValueSnapshotCache` に Inspect の評価用に実行中のオブジェクトへの参照を保持し、記録値は保持しない | run とプロジェクトの組ごとに、リングバッファ内のレコードへの参照を現在値として保持 | 保持しない | tick ごとの差分をコピーに反映し、リングバッファの保持範囲とは独立に保持 | 個別には保存せず、timeline と trace-log から算出 |
| **チェックポイント**（シーク用に求めた tick C 時点の両層の累積状態） | 保持しない | Flight Recorder に `FlightRecorderCheckpointIntervalTicks` ごとに 1 つ保持 | 出力しない | 保持しない | 記録形式に含めず、Observation が Recording を開くときに作成 |
| **held**（有限または無期限の WaitPoint で停止中のスレッド） | `StoppedThreadRegistry` で一覧を管理し、送信するすべての tick に一覧全体を含める | run とプロジェクトの組ごとに現在値を保持し、一覧が変化した tick だけ `Trace Tick Record` にも記録 | trace-log の held 行に、一覧が変化した tick だけを記録 | 現在値のコピー | trace-log.jsonl の held 行と meta の `atStart.held` |
| **最後の待機**（文ごとの最後の待機の終了を示す `Waited Statement`） | 保持しない | run とプロジェクトの組ごとに、有限と無期限の両方の待機終了を現在値に反映 | trace-log の waitEnd 行 | 現在値のコピー | trace-log.jsonl の waitEnd 行 |
| **今のセット**（観測事実が参照する `ObservationSetRef`） | デバッガが記録する事実のため保持しない | run とプロジェクトの組ごとに、tick の処理時点の観測設定から今のセットを取得して保持 | trace-log の currentSet 行とチャンクの先頭行 | 記録のコピーを Trace Log の行と Timeline のマーカーに使用 | trace-log.jsonl の起点の状態と currentSet 行 |
| **`Notice`**（デバッガ自身の報告） | 保持しない | デバッガの起動中は `DebuggerHostOptions.NoticeRetentionCount` 件を上限とするリングバッファに保持 | 出力しない | 同じ件数を上限とする不変の列のコピー | 出力しない |
| **観測設定**（意図、ビルドへの対応付け、適用の報告） | 適用済みの観測設定 | 1 つの台帳にある観測設定の正本、プロジェクトとビルドの組ごとの最新の Binding Report、run とビルドの組ごとの最新の Applied Report | 出力せず、意図は `.rtd/config/observation/sets/` に永続化 | 意図の断面とビルドごとの Binding Report のコピー | 出力しない |
| **`Screenshot Frame`**（外部観測で画面が変化した tick ごとに 1 枚） | デバッガが外部から撮影するため保持しない | 画像はディスクの `session/runs/<run>/screenshots/` に保存し、インデックスはメモリに保持 | Observation が画像をメモリに保持しないため、保存先は左と同じフォルダ | 保持せず、`Screen` が関心のある tick の画像を、`Plugin Track` が表示範囲の画像を読み取りインターフェースから取得 | `runs/<run>/screenshots/` に範囲内の行と指定時点の画像を特定するための直前の 1 行をコピー |
| **`Screenshot Coverage`**（run とプロジェクトの組ごとの撮影状態） | 保持しない | `Held` と同様に run とプロジェクトの組ごとに現在値を保持 | `screenshots.jsonl` の撮影開始行と停止行 | 現在値のコピー | session と同じ開始行と停止行 |

**保持の単位と期間**: 各保存先は `Run` とプロジェクトの組を単位に観測事実を保持する。Observation は run の存続中に保持範囲を更新する。**run の終了時に接続が切れ、デバッガが登録を解除すると、履歴を読み取れなくなる**。このとき、`DebuggerHost` の読み取りインターフェースは null を返す。

UI ストアは終了した run の断面も残す。利用者は run の終了後も、UI の断面で最新記録値を確認でき、Recording で記録を閲覧できる。

Observation が履歴を欠損なく保持する必要があるのは、保持範囲内だけである。デバッガは保持範囲外の記録を、session のファイルでは現在のセッション中だけ、recordings のファイルでは永続的に保存する。UI は履歴を複製しない。

**両層の保持範囲**: Layer 1 のリングバッファの容量の既定値は 3,000 tick で、5 分に相当する。Observation は Layer 1 のリングバッファから破棄する Activity Diff を Baseline に反映する。

Observation は Layer 2 のリングバッファの保持範囲を Layer 1 に合わせる。Layer 1 は文の実行があった tick だけを記録する。Layer 2 は、出来事、欠損、held の変化、今のセットの切り替えのいずれかがあった tick だけを記録する。記録する tick が両層で異なるため、独立した 2 つのリングバッファの容量を同じ件数にしても、保持範囲は一致しない。Layer 1 を基準にすると、Recording の `gaps` に記録するのは、Layer 2 自身の上限（件数とメモリ）による保持範囲の先頭部分の欠損だけになる。

**Layer 2 の保持方法**: Observation は事実の性質に応じて 3 種類の方法を使い分ける。

1. **tick ごとのレコード**: Observation は hit、待機の開始と終了、欠損の記録を `Trace Tick Record` としてリングバッファに追加する。held が変化した tick には held も含める。これらはその tick に起きたことを示すため、Observation は保持範囲から外れたレコードを破棄する。
   - Observation は、どの tick 以降の記録が完全かを示す境界を残す。デバッガは境界より前の区間が保持範囲内にあれば、Recording の meta の `gaps` にその区間を記録する。
   - Observation は破棄するレコードの held と最後の待機を保持範囲の起点の状態に反映する。この状態は Layer 1 の Baseline に相当する。
2. **累積状態**: Observation は最新記録値、held、最後の待機を、履歴の保持範囲とは独立に現在値として保持する。過去の時点の状態は、現在値の更新と同じ関数でチェックポイントから復元する。
3. **番号で参照する表**: hit と待機の出来事は Execution Node を番号で参照する。節を作成時の tick のレコードに含めると、その tick が保持範囲から外れたときに、ほかの出来事がまだ参照している節も失われる。そのため、Observation は run ごとに 1 つの表で節を管理し、参照がなくなった節を破棄する。

**記録の更新と破棄**: デバッグ対象とデバッガは、表のデータを次の規則で更新する。

- **Layer 2 の出来事**: デバッグ対象は出来事をバッファに追加するときに番号を付ける。上限を超えた分は破棄し、破棄した件数と最初に破棄した番号を記録する。
  - デバッガは session の trace-log を 600 tick または 500 万文字で分割し、10 ファイルを保持する。保持期間は最長で約 10 分である。
- **Execution Node**: デバッグ対象は再送区間（`ResendIntervalTicks`）が変わると、hit や待機の出来事が参照する節を祖先とともに再送する。そのため、デバッガは保持範囲内の出来事が参照する節を、その出来事と同じ再送区間で少なくとも 1 回は受信している。
  - Observation は区間ごとに、各節を最後に受信した tick を基に、保持範囲内のどの出来事からも停止中のどのスレッドからもたどれない節を破棄する。
  - デバッガは session に hit と待機を書き込むときに、そのチャンクにまだない節を親から順に書き込む。
- **最新記録値**: Observation は Layer 1 の累積と同様に、tick ごとに差分を現在値に反映し、値が変わった文を tick の更新に含める。
- **チェックポイント**: Observation は既定で 300 tick ごと、すなわち 30 秒ごとにチェックポイントを作成する。1 つのチェックポイントの大きさは 1 文あたり約 16 バイトである。Observation は Baseline より前になったチェックポイントを破棄する。
- **held**: デバッグ対象は一覧が変化した tick も送信する。Observation は受信した一覧で現在値を置き換え、スレッドごとに停止時刻、待機時間の上限、待機開始の番号、節の番号を保持する。run の終了時と再接続時には、すべてのスレッドの停止を解除した状態にする。
- **最後の待機**: Observation は待機の終了のたびに現在値を更新し、最終実行 tick と同様に保持する。
- **今のセット**: Observation は初期値を保持範囲の起点の状態に含め、セットの ID が変わった tick にだけ切り替えを記録する。
- **`Notice`**: Observation は排他制御によって処理を直列化し、run が終了しても報告を削除しない。UI ストアは構築時に読み取りインターフェースから報告を取得し、その後はイベントを受け取るたびにコピーを置き換える。

**保持量と画像の設定**: デバッガは各設定値の定義を 1 か所にまとめる。

- `DebuggerHostOptions` は、保持する tick 数、メモリ上限、trace-log の保持量、`Screenshot` の run ごとの容量上限を定める。
- `ScreenshotEncodingOptions` は、`Screenshot` の縮小と符号化に使う値を定める。対象は、画像の長辺の既定値と観測設定で指定できる範囲、サムネイルの長辺、JPEG の品質である。
- UI は、保持範囲より前の記録について session のファイルの参照を案内するために必要な値を、`DebuggerHost` に問い合わせる。

**外部観測**: デバッガは観測スレッドで画面を撮影しない。観測スレッドは tick を高頻度で直列に処理するため、数十 ms かかる撮影をこの処理に含めない。

- **`Screenshot Frame`**: Observation は Layer 1 の最新 tick から `FlightRecorderRingTicks` の分だけさかのぼった範囲で、run ごとの容量上限まで画像を保持する。古い画像のファイルを削除してインデックスを圧縮し、保持範囲の境界を残す。
  - デバッガは Freeze の際に、指定時点の直近の画像を取得するための直前の 1 行も含めてコピーする。`recording-info.json` の run の項目には同梱した件数とバイト数を記録する。
- **`Screenshot Coverage`**: 撮影ワーカーは、対象のウィンドウを特定したとき、見つけられなくなったとき、ウィンドウが最小化されたときに撮影状態を更新する。利用者や AI エージェントが撮影の設定を追加または解除したときと、run が終了したときにも更新する。
  - デバッガは撮影の失敗や対象のウィンドウが見つからなくなったことを、`Notice` ではなく観測事実として `Screenshot Coverage` の行に記録する。

### 各操作がどこから取り出すか

次の表は、UI と AI エージェントが操作ごとに参照するデータと、要求やデータの経路を示す。

| 操作 | 取得元 | 経路 |
|---|---|---|
| UI のライブ表示（Heatmap、Explorer、Methods、ステータスバー） | UI ストアの断面 | UI ストアが tick イベントの内容をコピーし、ペインが純関数による投影の結果を表示する |
| UI の Watch（関心のある文の最新記録値） | UI ストアの断面 | ライブ表示と同じ |
| UI の Trace Log（ライブ） | Observation の Layer 2 のリングバッファ | ペインがストアの読み取りインターフェースを介して `DebuggerHost` の Capture に表示範囲の tick だけを指定し、取得結果を投影する |
| UI の Inspect | デバッグ対象の `LatestTraceValueSnapshotCache` を使ったライブの評価 | ペインが `Public/` の要求インターフェースと要求アダプタを介して `DebuggerHost` に評価を要求し、`DebuggerHost` が通信でデバッグ対象に要求を送る |
| UI の Timeline（run の活動量と関心のある場所の hit） | Observation の Layer 1 のリングバッファ | ペインがストアの読み取りインターフェースを介して `DebuggerHost` の Capture に tick の範囲を指定し、Activity Diff をそのまま取得して投影時に活動量などを集計する |
| UI での Recording の閲覧とシーク | Observation が読み込んだ読み取り専用の Recording の履歴 | Observation のデコーダーがファイルを読み込み、シーク時に UI が tick T の観測断面を取得して、ライブと同じ適用経路でタブの断面を置き換える |
| UI の `Screen`（関心のある tick の画面）と `Plugin Track`（サムネイル） | Observation の `Screenshot` の履歴（ライブでは session で順次更新する画像、Recording では `Opened Recording`） | ペインがストアの読み取りインターフェースを介して `IObservationRuns` に tick T を指定して `Screenshot Frame` を取得するか、tick の範囲を指定して `Screenshot History` を取得する |
| UI と AI エージェントによる観測設定の読み書き | Observation の観測設定 | UI のペインは要求アダプタを介して `DebuggerHost` を呼び出し、AI エージェントは Control API を呼び出す |
| 利用者または AI エージェントによる Freeze | Observation の両層のリングバッファと、ディスク上で順次更新する `Screenshot` の履歴 | デバッガが両層の履歴を同じ時点で取得し、`recordings/` にシリアライズして、同じ tick 範囲の `Screenshot` の行と画像をコピーする |
| AI エージェントによるライブの記録の読み取り | Control API の履歴と断面の読み取り、文の検索、または `session/` のファイル | AI エージェントが HTTP で問い合わせるか、`execution-activity.jsonl`、`trace-log/`、`run-info.json`、`screenshots/` を直接読み取る |
| AI エージェントによる Inspect と Freeze | `DebuggerHost` の命令 | AI エージェントが UI と同じ契約で Control API（`/api/*`）を呼び出す |
| AI エージェントによる過去の記録の読み取り | `recordings/` のファイル | AI エージェントが run-info とビルドスナップショットを同梱した Recording のファイルだけを使って読み取る |
| UI と AI エージェントによる `Notice` の読み取り | Observation の `Notice` のリングバッファ | UI はストアのコピーを参照し、AI エージェントは `GET /api/notices` で一覧を取得するか、`?after=<sequence>` を指定して差分を取得する |

各操作でのデータの扱いを補足する。

- **Inspect**: デバッガは評価結果を観測事実として記録しない。
- **Recording**: UI はライブのリングバッファと同じ読み取りインターフェースを使う。シーク時の処理は「Recording の読み取り」に記載する。
- **画面の画像**: Observation は tick T 以前で最も新しい画像を T 時点の画像として返す。要求時にファイルから画像を読み取り、**バイト列で返す**。UI はファイルパスを扱わない。
- **観測設定**: UI は、観測セットの作成、名前と注記の変更、削除、切り替えと、行単位、`Screenshot` 単位の操作を行う。AI エージェントは、観測セット全体の置換、削除、切り替えと、行単位、`Screenshot` 単位の操作を行う。受理結果、読み取りインターフェース、変更イベントは [configuration-persistence.md](configuration-persistence.md)「観測設定の適用モデル」に記載する。
- **Freeze**: デバッガは同じロックを取得した状態で両層の履歴を同時に取得するため、両層の tick の範囲が一致し、末尾も欠落しない。
- **ライブの記録**: AI エージェントが HTTP で tick の範囲を指定すると、デバッガはレコードの列を返す。AI エージェントが tick T を指定すると、デバッガは観測断面を返す。どちらの場合も、デバッガは返せなかった範囲の境界を示す。
  - AI エージェントはファイルと行を指定して文を検索でき、文を 1 つ指定してその文の直近の観測事実を取得できる。デバッガは HTTP で画像を配信しない。
- **Control API**: エンドポイントの到達範囲は [threat-model.md](../security/threat-model.md) に、AI エージェントの操作手順は [`.rtd/SKILL.md`](../../../.rtd/SKILL.md) に記載する。
- **過去の記録**: 「開いた Recording」は UI の関心のモードに関する概念である。デバッガは Recording の内容を読み取る HTTP エンドポイントを提供しない。`GET /api/recordings` は、デバッガが現在開いている Recording をどこまで読み取れたかだけを返す。
- **`Notice`**: UI ストアは構築時に `GetNotices()` で全件を取得し、その後は `NoticeReported` を受け取るたびにコピーを置き換える。Application のうち、観測設定の受理、登録、Recording の読み込みなど、各処理の結果を判断できる箇所が報告を発行する。

**共通の契約**: `DebuggerHost` は命令、観測設定、読み取りの契約を 1 か所で定義する。対象の指定には、観測設定や session と同じく run id、`BuildId`、`ProjectStableKey`、statementId を使う。詳細は [configuration-persistence.md](configuration-persistence.md)「識別子の語彙」に記載する。

UI のインターフェースと HTTP は、この契約をそれぞれの呼び出し形式に対応付けるだけで、UI 専用の操作は設けない。HTTP ハンドラと `DebuggerHost` は同じオーケストレーターに処理を委譲する。HTTP ハンドラは検証処理を実装しない。

**問題の判定と通知**: オーケストレーターは問題を判定し、UI と HTTP のどちらからでも結果を読み取れるようにする。対象は ui/problems.md「問題の表示」の軸 1 にあるランプの現在値、事実の列の記録、`Notice` である。UI ストアや投影だけで問題を判定すると AI エージェントが結果を読み取れないため、UI では判定しない。

UI と AI エージェントは同じデータを異なる方法で取得できる。UI は性能上の理由で tick ごとの差分をイベントで受け取る。AI エージェントは断面や範囲を指定してデバッガに問い合わせるほか、デバッガが tick ごとの事実を書き込む session のファイルを直接読み取る。

**1 回限りの命令**: デバッガは 1 回限りの命令を観測設定に含めない。観測設定は全体を置き換える冪等な宣言であり、要求時に 1 回だけ実行する操作を表せないためである。詳細は [configuration.md](../reference/configuration.md)「観測設定の正本と変更の経路」に記載する。

### Recording の読み取り

Freeze の実行時に、Observation はメモリ上の両層のリングバッファから履歴を取得し、ファイルに書き込む。Recording を開くときは、逆に Observation がファイルから履歴をメモリに読み込み、**UI が LIVE と同じインターフェースから履歴を読み取る**。

**履歴の読み込み**: Observation は読み込んだ Recording を読み取り専用の履歴として保持する。記録形式を定義する Observation にデコーダーも実装し、読み込み処理と書き込み処理でスキーマの定義を共有する。UI ストアは履歴を保持しないため、読み込んだ Recording 自体は格納しない。

Observation は、ライブのリングバッファと Recording に共通の 2 種類の読み取りを提供する。

- **時点の指定**: UI が tick T を指定すると、Observation はその時点の観測断面を返す。
- **範囲の指定**: UI が tick の範囲を指定すると、Observation はその範囲のレコードの列を返す。

両層とも、読み取りの基本単位は LIVE の更新と同じ 1 tick である。範囲の指定は、UI が表示範囲をまとめて取得するための方法であり、各 tick の記録を順に読み取ることに相当する。

**最新記録値**: Observation は、文の実行時に最後に取得した値を、その実行が履歴の保持範囲から外れた後も保持する。デバッガは Recording の `atStart` に保持範囲の起点の状態を記録する。これにより、ライブの現在値、シーク時の断面、Recording で最新記録値の意味が一致する。

Observation は Layer 2 のメモリ上限に達すると、Layer 1 より先に Layer 2 の記録を破棄することがある。指定した tick T がこの区間内にある場合、Observation は累積状態に反映できなかった区間を断面に記録する。最終実行 tick がその区間にある文については、最新の値が「ない」のではなく「分からない」と判定する。

**tick T 時点の値**: 観測断面と UI ストアは、文の最終実行時にデバッグ対象が値を取得したかどうかを `LatestTraceStatus` で示す。どちらも `ObservationSnapshot.LatestTraceStatusFor` だけを使って判定する。

- **最新記録値との違い**: Observation は、最後に取得した値がどこにあるかを示すため、判定結果にかかわらず最新記録値を保持する。UI と AI エージェントがその値を T 時点の値として扱えるのは、デバッグ対象が最終実行時に値を取得したと判定された場合だけである。UI と AI エージェントは、それより前に取得した値を T 時点の値の代わりに使わない。
- **判定の粒度**: 判定の単位は tick である。デバッグ対象がある文の実行時に値を取得し、同じ tick 内で再びその文を実行したときに値を取得しなかった場合も、判定結果は「取得した」となる。
- **実行と値の記録の対応**: デバッグ対象は文の実行を記録してから値を書き込む。この間に tick を送信すると、値は次の tick に含まれる。
  - この場合、送信処理を行う `RuntimeObservationEmitter` は、バッファから取得した出来事に対応する文の実行ビットを、値を送信する tick にも設定する。そのため、値を含む tick には必ず実行の記録もあり、その tick での判定結果が「取得しなかった」になることはない。

**チェックポイント**: Observation はシークを高速化するため、累積状態からチェックポイントを作成する。Observation は履歴の保持範囲に合わせてチェックポイントを管理し、全体で共有する LRU キャッシュを使わない。チェックポイントは派生データであり、Recording の記録形式には含まれない。

**読み取り結果の報告**: Observation は読み取りインターフェースでプロジェクトごとの復元結果、同梱の Map の状態、破損した行の数を返す。復元に失敗した場合は、ファイルの欠落、サイズの上限超過、ファイルの破損、保存先の外を指すパスを区別して理由を示す。UI は結果を事実の列に表示する。表示箇所は Explorer のアイコンと Trace Log の先頭の行である。

**ソースと Map の取得元**: Observation は Recording 内の `builds/` を参照し、run とプロジェクトの組ごとに Map とソースの保存先を返す。UI ストアはこの読み取りインターフェースだけを使う。

Recording は単体で完結するため、スナップショットがない場合、UI はディスク上の現在のソースを使わずに「読み取れない」と表示する。ライブではスナップショットがない場合に限り、UI はディスク上の現在のソースを使う。

**断面の適用とイベントの区別**: シーク時に UI は tick T の断面を要求し、ライブの tick をコピーするときと**同じスナップショット型と適用経路**でストアの断面を更新する。投影とペインはデータの取得元を区別しない。

デバッガはシーク時に `ObservationTickReceived` を発行しない。このイベントを購読する session の書き込み処理、Flight Recorder、run の選択を追従させる処理が、Recording の tick を現在の観測事実として扱ってしまうためである。

UI ストアは更新内容に応じて 2 つの方法で断面を更新する。

- **LIVE の最新の tick**: UI ストアは tick の更新に含まれる差分を現在の断面に適用する。
- **シークと Recording**: UI ストアは累積状態を計算済みの断面で現在の断面全体を置き換える。この方法で、UI は過去の tick に戻るシークも処理できる。

どちらの場合も、Observation は同じ関数で累積状態を計算する。

**シークの制御**: ペインは Observation を直接参照せず、FocusState の tick を変更するだけである。各タブの Seek Policy は、run の選択を追従させる処理と同じく、画面を描画しないペインとして動作する。関心のある tick が変わると、Seek Policy はそのタブの UI ストアに tick T の断面を取得させ、現在の断面を置き換えさせる。

UI ストアの共有部分はプロセスごとに 1 つあり、FocusState はタブごとに 1 つある。観測事実と関心を分離するため、UI ストア自体は FocusState の変更を購読しない。断面の取得元は Observation だけであり、断面の置換は Recording、run、T を引数とする純関数で表せる。

**タブごとの断面**: UI ストアは開いた Recording の断面をライブの断面と分けて管理する。各タブ（circuit）はストアのタブごとの部分に 1 つの Recording の断面を保持する。ストアの 2 段構成は [ui-internals.md](ui-internals.md)「設計原則（骨格）」に記載する。

- **共有範囲**: 最新時点は全タブで共通のため、UI ストアは共有部分に最新の断面を 1 つだけ保持する。固定した時点はタブごとの関心によって異なるため、UI ストアは固定した断面をタブごとに保持する。2 つのタブで同じ Recording を開いても、一方のシークは他方に影響しない。
  - Recording について、共有部分が提供するのは `OpenRecordingAsync` と履歴の読み取りインターフェースだけである。`OpenRecordingAsync` は断面とともに Recording の借用情報を返す。
- **参照先の選択**: 同じ run id がライブと Recording の両方に存在する場合があるため、UI ストアは両者を別々に管理する。UI は関心のモードに応じて参照先を選ぶ。
- **時点の指定**: 断面を設定する `IObservationState.Seek` は参照先にかかわらず同じ形式で tick T の指定を受け付ける。このメソッドを呼び出すのは Seek Policy だけである。
  - LIVE で時点を固定している間、Seek Policy はライブの tick ごとに `Seek` を呼び出す。UI ストアは保持範囲の先頭だけを問い合わせ、指定時点の断面を復元できるかどうかを判定する。この問い合わせの処理コストは小さい。
- **書き込みと解放**: ライブの最新の断面には観測スレッドだけが書き込む。Recording の断面と LIVE で固定した断面には、そのタブのレンダラーだけが書き込む。どの断面も書き込み元が 1 つだけなので、ロックは不要である。
  - 切断後に保持期間が過ぎてスコープが終了すると、DI コンテナがストアの視点ごとの部分を破棄する。このとき、ストアは Recording の借用を終了する。
