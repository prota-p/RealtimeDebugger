# 問題の表示の仕様

この文書は、デバッガが問題をどのように分類し、画面のどこに、どのような形式で表示するかを定める。画面の構成は [ui/overview.md](overview.md) に記載する。

## 問題の表示

デバッガが利用者に知らせる問題には、要求の拒否、処理の失敗、記録の欠損、情報の不一致がある。デバッガは、問題ごとに個別の表示位置を決めるのではなく、問題の種類と表示形式の 2 つの軸に沿って共通の規則を適用する。

目的は、利用者が表示内容を誤って解釈するおそれがあるときに、同じ場所で問題に気づけるようにすることである。記録の欠損については、[recording.md](../recording.md)「記録の保証: 欠損した範囲は必ず記録する」に記載する。

### 軸 1: 種類（何の事実か。正本と有効な期間を決める）

問題の種類によって、デバッガが問題の情報をどこに保持し、いつまで有効とするかが決まる。

| 種類 | 情報の内容 | 正本の保持先 | 有効な期間 | 例 |
|---|---|---|---|---|
| **ランプ**（状態型） | 現在の環境や状態 | 現在値の項目（観測状態ストアの断面、または読み取りインターフェースが示す境界） | 条件が変わるまで | Unbound、Invalid、Watch Expression のコンパイル拒否、永続化の失敗、出力先がない状態、ソースの不一致、`Observation Loss` の累計、`Observation Usage`、run の終了状態、保持範囲の境界、同時に開ける Recording の数の上限、目次を読み取れない Recording、表示の遅れ、関心の規則の評価の失敗 |
| **事実の列** | 記録の内容 | 記録そのもの（観測事実と同じ系列） | 記録に残り続ける | `Observation Loss`（tick の範囲に対応する欠損）、run 全体の欠損、開いた Recording で読み取れなかったプロジェクト、行、節、Freeze で除外したプロジェクト、Recording の `gaps`、Recording の Build Snapshot の欠落、`Wait Event` |
| **ベル**（出来事型） | デバッガが操作や登録の要求を拒否したこと | `Notice` | 通知の対象によって決まる期間（規則 2） | 利用者が UI から要求した設定操作や AI エージェントが要求した設定操作の拒否、登録の拒否、デバッガが run を特定できないか、すでに run を保持していないために記録しなかった観測 |
| **ペイン内の一時情報** | 要求への応答と UI 自身の判定 | 該当するペインのみ | 次の操作まで | 応答待ち（pending）、Inspect の結果、要求の送信失敗、Watch に追加する式の重複、ペインの描画中の例外、Focus Link で開けなかった項目 |

run 全体の欠損には、デバッガが run の記録に含められなかった観測と、session のファイルに書き込めなかったものがある。ペイン内だけで保持する情報は、ほかのペインには影響しない。デバッガは、そのペインで次の操作を受け付けたときに情報を破棄する。

デバッガは、ペイン内だけで扱う問題以外を、次の 3 つの基準で分類する。

1. 「事実の列」は、記録の内容についての事実で、後から変わらないものを表す。
2. 「ランプ」は、現在の環境や状態についての情報で、条件が変わると解消するものを表す。
3. 「ベル」は、デバッガが操作や登録の要求を拒否したという出来事を表す。

次の表は、分類を誤りやすい例を示す。

| 問題 | 誤った分類 | 正しい分類 | 理由 |
|---|---|---|---|
| run 全体の欠損（未登録の BuildId の観測など） | ランプ（run の実行中だけ続く状態） | 事実の列 | 欠損は記録に残るため、範囲が run 全体でも tick 単位の欠損と同じ種類である |
| デバッガが Recording から読み取れなかったプロジェクト | ベル（デバッガが読み込みを省略した出来事） | 事実の列 | デバッガが要求を拒否したのではなく、読み込んだ Recording の内容にプロジェクトが欠けている |
| デバッガが目次を読み取れない Recording | 事実の列 | ランプ | デバッガが内容を読み取る前のディスクの状態であり、目次を読み取れる状態に戻れば解消する |
| 終了通知なしで切断した run で、最後に受信した tick より後の状態が分からない | 事実の列（記録に残る欠損） | ランプ（run の終了状態の一部） | 同じ run が再接続し、デバッグ対象が続きを再送すると解消するが、再接続しなければ残る |
| 画面の表示用データの更新が遅れ、再取得にも続けて失敗している | ベル（`Notice` を 1 回発行） | ランプ（Explorer の run の行のバッジ） | デバッガは要求を拒否しておらず、表示用データが最新になれば解消する |

表示用データの再取得に続けて失敗している間、デバッガは Explorer の run の行のバッジのツールチップで、ログを参照するように案内する。

### 軸 2: 形（読み手の見方。どこで気づかせるかを決める）

| 表示形式 | 利用者の見方 | 表示条件 | 表示位置 |
|---|---|---|---|
| **アイコンやバッジ** | 個々の項目を確認する | 画面に問題の対象となる項目がある | ガター、Explorer の行、Observation Sets の行、Recordings の一覧の行 |
| **通知バー** | ペインの内容を確認する | 問題のために利用者が現在の表示内容を信頼できないか、デバッガが内容を表示できない | ペイン上端の 1 行（規則 3） |
| **記録の列** | 時間の経過に沿って確認する | 問題が特定の tick の範囲に対応するか、run 全体または Recording 全体に関係する | Trace Log の行、Timeline（run 全体や Recording 全体の問題は列の先頭） |
| **ステータスバー** | 画面全体の状態を確認する | 利用者が表示中の場所以外で起きた問題に気づかないと、表示内容を誤って解釈するおそれがある | 画面下端の件数とアイコン |

ステータスバーで知らせる問題には、設定が有効でないこと、スレッドが停止していること、記録に欠損があること、デバッガが要求を拒否したことがある。

- **表示形式の選択**: デバッガは、問題の種類ではなく、利用者がどのように画面を見たときに誤解するおそれがあるかによって、表示形式を選ぶ。1 つの問題を複数の形式で表示してもよい。
- **正本の保持先**: デバッガは、1 つの問題の正本を 1 か所だけに保持する。同じ問題の正本を状態と記録の両方には保持しない。利用者は、アイコン、通知バー、ステータスバーから正本の情報を確認できる。
- **ベルの表示**: デバッガは、操作を要求した画面の通知バーに応答を表示し、項目にアイコンを付けない。要求に対する応答をアイコンで示すと、利用者がその項目に固有の状態と誤解するおそれがあるためである。
- **画面と API の対応**: デバッガは、API やファイルで確認できる問題を含め、すべての問題を画面に表示する。AI エージェントも、利用者が画面で確認できるすべての問題を読み取れなければならない。読み取りインターフェースの構成は observation-store.md「観測事実の保持と取り出し」に記載する。
- **表示する値がない場合**: デバッガは、文の未選択、Tracepoint の未設定、hit がまだない状態、Layer 2 の「分からない」という状態、値ツリーの式を評価できない状態を問題として扱わない。表示する値がないことをメッセージやアイコンで示し、問題の件数には含めない。
- **重要度**: デバッガは問題を重要度（severity）で分類しない。UI は問題を通知するだけで、問題によって動作を変えない。

### 規則

1. **表示位置と件数の集計**: デバッガは、問題の対象や通知先の近くにアイコンと通知バーを表示する。件数は上位の項目ごとに集計し、最終的にステータスバーに表示する。下位の項目には集計結果を表示せず、タブ名にも件数のバッジを付けない。
   - デバッガは、設定項目、プロジェクト、run、デバッガ、Recording の識別子で問題の対象や通知先を特定する。投影の処理で識別子と関心を照合して表示位置を決め、各ペインには投影結果だけを表示する。
2. **表示期間**: UI は、一定時間後に自動的に消える通知（トースト）を使わない。状態が変わるとランプの表示を終了するが、事実の列からは問題を削除しない。
   - `Notice` の有効期間は通知の対象によって決まる。設定操作の拒否は `Revision` が進むまで、登録の拒否は該当する run の実行中だけ有効である。
3. **通知バー**: デバッガは、各ペインに共通の 1 行の通知バーを、通知する内容がある場合にだけ表示する。表示位置は、ペイン上端のタイトル行の下、ペイン内のツールバーの上である。デバッガは、通知バー 1 行分だけペインの内容を下に移動する。
   - デバッガは、ペインの表示内容を信頼できない理由や表示できない理由を、ランプまたは事実の列から、成立している種別ごとに 1 行ずつ表示する。`Notice` は、これに加えて最大 1 行表示する。
   - 同じ通知先に有効な `Notice` が複数ある場合、デバッガは最新の 1 件と残りの件数を表示する。利用者が通知バーにポインターを合わせると、デバッガは全件を表示する。
   - デバッガは、Code、Observation Sets、Values に `Notice` と状態の通知バーを表示する。Recordings と Screen には、状態の通知バーだけを表示する。Explorer と Methods では、これらの問題を行のアイコンやバッジだけで示す。
   - UI は、要求の送信に失敗した場合や、利用者がすでにある式を追加しようとした場合に、操作を開始したペインの通知バーに理由を表示する。メニューからの操作ではメニューを開いたペイン、モーダルダイアログからの操作ではダイアログを開いたペインが該当する。
   - 要求の失敗を通知バーに表示するペインは、Code、Observation Sets、Values、Trace Log、Explorer、Methods である。利用者が同じペインで次の要求を行うと、UI は通知を消す。
   - ペインの描画中に例外が発生した場合は、デバッガはペインの内容を通知バー `renderFailed` に置き換える。これは Recordings の一覧を含むすべてのペインに適用する。ほかのペインは動作を続ける。
   - デバッガは、描画に失敗したことと詳細をログで確認できることを通知バーに表示し、再描画の操作を提供する。再描画に失敗した場合も、古い表示のまま更新を停止するのではなく、同じ通知バーを表示する。
4. **ステータスバーの件数**: デバッガは、ステータスバーに現在の正確な件数を表示する。利用者が件数をクリックしたときは、関心を移すだけでペインは開かない。
   - `Observation Loss` のうち、デバッグ対象での欠損とデバッガの tick 処理での欠損だけは、デバッガが run の開始時点からの累計を表示する。run 全体の欠損は累計に含めず、記録が完全でない run の数を併記する。
   - デバッガは、run 全体の欠損の記録がある run と、終了通知なしで切断した run を、記録が完全でない run として数える。session のファイルに書き込めなかっただけの場合は数えない。
   - デバッガは、クリックした位置の近くに、件数の内訳をペインではなくポップアップで表示してもよい。現在の対象は `usage` である。詳細は [observation-usage.md](../observation-usage.md)「画面」に記載する。
   - ポップアップの行のメニューから利用者が行った要求に失敗した場合、デバッガはステータスバーに失敗を表示する（`requestProblem`）。
5. **翻訳の対象**: UI は、列挙型の値と位置の組で受け取る情報を `IUiText` で文章に変換する。対象は検証エラー、対応付けとコンパイルの状態、Inspect の状態である。
   - UI は、バックエンドから文章で受け取った情報を診断データとしてそのまま表示する。対象は対応付けの `Reason`、コンパイルの `ErrorSummary`、永続化の `Message`、Inspect の `ErrorSummary`、`Notice` の `Detail` である。

| 問題の対象または通知先 | アイコン、バッジ、通知バー | 記録の列 | ステータスバーの集計項目とクリック時の移動先 |
|---|---|---|---|
| 設定項目 | ガター（Map に該当する文がある場合）、Observation Sets の行 | — | `config`（Unbound、Invalid、コンパイル拒否、永続化の失敗の合計）、該当する設定項目の文に順に移動 |
| プロジェクト | Explorer のプロジェクトノード、Code の通知バー | Trace Log の lost 行、Timeline のマーカー | 設定項目の件数に合算 |
| run | Explorer の見出しと展開した一覧の run の行に、後継の run を特定できないことを示すバッジ、記録の欠損を示すアイコン（`data-run-incomplete`）、表示の遅れを示すバッジ（ランプ `data-display-lag`） | Trace Log の先頭の行（run 全体の欠損と終了通知のない切断） | `runs`、`held`（スレッドが無期限に停止している次の文に移動）、`loss`（移動せず、記録が完全でない run の数を併記） |
| デバッガ | Observation Sets の先頭の通知バー、Recordings の通知バー | — | `config`、`notices`（有効な `Notice` の件数を表示し、クリックすると最新の通知先に移動） |
| 画面全体（関心を自動で変更する規則） | — | — | `policiesFailed`（ランプ）、移動なし |
| Recording | Explorer のプロジェクトノード（読み取りに失敗したか、Freeze で除外したプロジェクト）、Code の通知バー、Recordings の一覧の行、Recordings の通知バー（`recordingListStale`） | Trace Log の先頭の行（読み取りに失敗した内容と除外した内容）、Timeline の境界（`gaps`） | 集計しない |

- **run**: デバッガは、記録の欠損を示すアイコンのツールチップに理由の一覧を表示する。欠損の記録の詳細は Trace Log の先頭の行に表示する。
- **画面全体**: デバッガは、関心を自動で変更する規則の評価に失敗している間だけランプを表示し、ツールチップに該当する規則を表示する。規則を評価するペインは画面に表示しないため、通知バーを配置できない。そのため、ステータスバーがこの問題の情報の保持先になる。
- **Recording**: デバッガは、目次を読み取れない場合、書き込み中の場合、Freeze で除外したプロジェクトがある場合（`data-recording-incomplete`）に、Recordings の一覧の行に状態を表示する。問題は開いている Recording の内容に限られ、ほかの場所の表示を誤解する原因にはならないため、ステータスバーには集計しない。

### 全件を見る場所

- **設定の問題**: 利用者は、状態型の設定の問題をすべて **Observation Sets** で確認できる。Observation Sets は、問題を集めた診断用のタブではなく、観測設定の一覧である。
  - デバッガは、今のセットのすべての行と常に有効な `Screenshot` を一覧に表示し、問題のある項目にアイコンを付ける。永続化の失敗は先頭の通知バーに表示する。今のセット以外の観測セットについては判定しない。
- **`Notice`**: デバッガは、通知バーに最新の 1 件と残りの件数 `+N` を表示する。利用者が全件を一覧できるペインはない（未実装: [B177](../../development/backlog.tsv)）。AI エージェントは `GET /api/notices` で通知を取得できる。
  - デバッガは、直近の一定件数だけを保持し、古い通知から順に破棄する。通知には 1 から連続した通し番号を付け、この番号から破棄した件数を算出する。
  - 利用者が通知バーかステータスバーの `notices` にポインターを合わせると、デバッガは「ほかに N 件の古い通知を省いた」と表示する。ステータスバーのツールチップには、件数の意味とクリック時の移動先も表示する。
  - デバッガは、破棄した通知の通知先や、その通知が現在も有効かどうかを特定できないため、破棄した件数を `+N` と `notices` の件数に含めない。
- **`Observation Loss`**: 利用者は、Trace Log の lost 行とステータスバーの累計で欠損を確認できるため、デバッガは欠損専用のタブを設けない。

### `data-*` の語彙

デバッガは、通知バーの種別を `data-notice="<種別>"` という 1 つの属性で表す。ランプ、事実の列、`Notice` のいずれにも同じ属性を使う。属性値は、Control API の JSON と同じく、列挙型の値の名前を camelCase で表したものである。大文字と小文字の使い分けは coding-standards-ui.md「マークアップ」に記載する。

次の表は、問題の表示に関係する `data-*` 属性の意味と値を示す。

| 属性 | 意味 | 値 |
|---|---|---|
| `data-notice` / `data-notice-others` | 通知バーの種別、最新の 1 件を除く有効な Notice の件数 | 種別名（表の後に記載）、整数 |
| `data-notices-dropped` | ステータスバーの `notices` で、保持件数の上限を超えてデバッガが破棄した古い `Notice` の件数（有効な通知の件数には含めない） | 整数 |
| `data-binding` | 設定項目の対応付けの判定結果（Observation Sets では判定がない理由も区別する） | `bound` / `unbound` / `invalid`、ガターでは `none`（アイコンがない枠、run の対象外、報告の受信前）、一覧では `notSent`（未送信）/ `notInRun`（関心の run に該当するプロジェクトがない）/ `pending`（報告の受信前） |
| `data-rejected-expressions` | ガターの値の記録のアイコンで、デバッグ対象がコンパイルを拒否した式の数（1 件以上の場合のみ） | 整数 |
| `data-builds` | Observation Sets の行で、関心の run に同じキーのビルドが 2 つ以上ある場合の、設定が有効なビルドの数と総数（1 つの場合は属性なし） | `<効いている数>/<全部>` |
| `data-project-key-missing` | Explorer のプロジェクトノードで、`ProjectStableKey` がないため利用者が観測設定でプロジェクトを指定できないこと | `true` |
| `data-unreadable` | Explorer のプロジェクトノードで、Recording に Map がないためデバッガが断面を作成できないこと | `true` |
| `data-rtd-root` | Observation Sets と Recordings での出力先（`.rtd/`）の有無 | `available` / `unavailable` |
| `data-mode` / `data-recording-id` | ツールバーのルート要素での関心の参照先、Recording モードで表示中の Recording の ID | `live` / `recording`、Recording の ID |
| `data-time-position` / `data-pinned-tick` | 時間の位置（ツールバー、Timeline のルート要素）、ツールバーに表示する固定した tick | `latest` / `pinned`、整数 |
| `data-window-left` / `data-window-low` | ツールバーで、LIVE で固定した tick が保持範囲から外れるまでの残り秒数（毎 tick に実行があると仮定）、残り時間が 30 秒未満かどうか | 整数、`true` |
| `data-toolbar-action` / `data-toolbar-group` | ツールバーの操作、操作のグループ | `live` / `recordings` / `freeze` / `capturing` / `latest` / `quick-jump` / `arrangement` / `arrangement-menu` / `menu` / `about` / `stop`、`data` / `time` / `panes` |
| `data-freeze-state` / `data-expanded` / `data-recordings` | Freeze の状態、`recordings`、`capturing`、`quick-jump`、`menu` のボタンで開く表示を開いているかどうか、Recordings の一覧のダイアログ | `idle` / `saving`、`true` / `false`、`open` |
| `data-arrangement` / `data-selected`（ツールバー） | ウィンドウのルート要素 `data-shell="root"` では現在のペインの並びの名前、ツールバーの `data-toolbar-action="arrangement"` ではボタンで選択する並びの名前と、現在の並びに対応するボタンかどうか | `code` / `trace`、`true` / `false` |
| `data-freeze-failed` | Freeze の要求が完了しなかったこと（ツールバー内で次の操作まで保持） | `true` |
| `data-capturing-runs` / `data-capturing-list` / `data-capturing-run` / `data-capturing-project` / `data-capturing-action` | 撮影中の run の数、撮影中のアイコンをクリックして開く一覧、一覧の各行の run とプロジェクト、行の操作 | 整数、属性の有無、run の ID、プロジェクトのキー、`target` / `remove` |
| `data-recording-row` / `data-recording-id` / `data-recording-action` / `data-tick-count` / `data-recordings-unreadable` | Recordings の行、Recording の ID、操作、run ごとの記録の長さ、開けない Recording をまとめた行の開閉状態（`data-unreadable-count` は件数） | 行を識別する属性、Recording の ID、`close` / `refresh` / `delete`、整数、`open` / `closed` |
| `data-recording-unreadable` / `data-recording-writing` / `data-recording-incomplete` / `data-recording-badge` | Recordings の行で、目次を読み取れない理由、このデバッガが書き込み中かどうか、Freeze で除外したプロジェクトのうち欠損に該当するものの有無、欠損のアイコン | `unreadable` / `broken` / `oldFormat`、`true`、`true`、`incomplete` |
| `data-duration-seconds` / `data-recording-screenshots` / `data-recording-preview` / `data-preview` / `data-preview-other-runs` | Recordings の行で、run ごとの記録の実時間（目次に実時刻がなければ属性なし）、画像の有無、最初と最後の画像の表示状態、どちらの画像か、画像を含むほかの run の数 | 秒数を表す整数、`true`、`shown`、`first` / `last`、整数 |
| `data-new-recordings` / `data-recording-new` | `Recording` ボタンでは利用者が一覧でまだ確認していない Recording の数（0 なら要素なし）、Recordings の行では前回一覧を開いた後に保存された Recording かどうか（保存元は区別しない） | 整数、`true` |
| `data-recording-select` / `data-recording-select-all` / `data-selected-count` / `data-recordings-delete-confirm` | Recordings の削除時の行の選択状態（選択できない行は `disabled`）、削除可能な全行の選択状態、`Delete N…` ボタンの選択件数、削除の確認ダイアログ | `true` / `false`、`true` / `false`、整数、属性の有無 |
| `data-recording-usage` | Recordings に表示する、デバッガ全体で読み込み済みの Recording の数と上限（上限に達している間は通知バー `recordingLimitReached` を表示） | `<本数>/<上限>` |
| `data-config-row` / `data-config-kind` / `data-set-id` / `data-screenshot-project` / `data-jumpable` | Observation Sets の項目、項目の種類、観測セットの ID、`Screenshot` のプロジェクトのキー（`Screenshot` のみ）、移動先の位置の有無 | `set` / `row` / `screenshot`、ID、キー、`true` / `false` |
| `data-trace` / `data-wait` / `data-config-group` / `data-screenshot-count` | Observation Sets の行の値の記録の設定（有効、無効、設定なし）、待機時間（設定がある場合のみ）、常に有効な設定のグループ、グループ内の `Screenshot` の数 | `on` / `off` / `none`、待機時間を表す文字列、`always`、整数 |
| `data-trace-binding` / `data-wait-binding` | Observation Sets の行での値の記録と待機の対応付けの判定結果（行の `data-binding` は問題の大きい方の結果） | `bound` / `unbound` / `invalid` |
| `data-judgement` / `data-selected` | Observation Sets の項目の判定結果（対応付けとコンパイルのうち問題の大きい方、判定がなければその理由）、関心の文に対応する行かどうか | `ok` / `warning` / `notSent` / `notInRun` / `pending`、`true` |
| `data-mark-overlay` / `data-mark-dim` | 各ペインで対象のアイコンに重ねる状態（問題あり、応答待ち）、現在の run では設定が有効でないことを示す淡色表示 | `problem` / `waiting`、`true` |
| `data-config-action` | Observation Sets の操作 | `createSet` / `chooseSet` / `addScreenshot` / `more` |
| `data-set-create-input` / `data-set-name-input` / `data-set-note-input` / `data-note-input` / `data-expression-input` | Observation Sets の入力欄（新規セットの名前、今のセットの名前、セットの注記、選択した行の注記、選択した行の式） | 入力欄を識別する属性 |
| `data-current-set` / `data-current` / `data-set-note` / `data-note` | Observation Sets のルート要素にある今のセットの ID、`▾` の一覧の行が今のセットかどうか、セットの注記の有無、行の注記の有無 | ID、`true`、`true` / `false`、`true` |
| `data-set-chooser` / `data-set-choice` / `data-problems` | Observation Sets の `▾` で開く選択ダイアログ、一覧の行のセットの ID、問題の件数（今のセットの行のみ） | ダイアログを識別する属性、ID、整数 |
| `data-statement-text` / `data-row-note` / `data-not-in-run` | Observation Sets の行の文のテキスト（1 段目）、注記のテキスト（1 段目の場所の隣）、関心の run に含まれないプロジェクトの `Screenshot` に添える説明 | テキストを識別する属性 |
| `data-tone` | ガターのアイコンの濃さ（デバッガが設定を送信しているか、値の記録が無効か） | `own` / `off` |
| `data-operation-menu` / `data-operation-section` / `data-operation` | 操作メニューのルート要素、区画の対象、項目 | メニューを識別する属性、`statement` / `tracepoint` / `waitpoint` / `note` / `expression` / `set` / `screenshot` / `project` / `file` / `method` / `value` / `hit` / `wait`、項目名 |
| `data-operation-confirm` / `data-operation-confirm-choice` | 削除の確認用ポップアップのルート要素にある確認対象の項目、削除ボタン | 項目名、`remove` |
| `data-op-target` | 利用者が右クリックで操作メニューを開ける対象 | 区画の対象と同じ値 |
| `data-row-frame` / `data-row-expression` | 観測セットの行の枠、2 段目の式 | `trace` / `wait`、式の文字列 |
| `data-screenshot-target` | `Screenshot` の行に設定している撮影対象 | `process` / `window` / `desktop` |
| `data-screenshot-dialog` / `data-screenshot-dialog-heading` / `data-screenshot-target-option` / `data-selected` / `data-screenshot-window-input` | `Screenshot` の撮影対象を選択するモーダルダイアログ、設定先を示す 1 行、撮影対象の種類の選択肢、選択中の種類かどうか、ウィンドウのタイトルの一部を入力する欄 | ダイアログを識別する属性、見出しを識別する属性、`process` / `window` / `desktop` / `none`、`true` / `false`、入力欄を識別する属性 |
| `data-set-empty` / `data-danger` | Observation Sets で行がないセットの案内、入力内容も削除する操作（メニューの項目、確認用ポップアップの `Remove`） | 案内を識別する属性、`true` |
| `data-window-count` / `data-screenshot-window-choice` / `data-current` | ダイアログの一覧にある現在のウィンドウ数、各行のウィンドウのタイトル（候補は `data-selected` で識別）、現在の指定に一致するかどうか | 整数、タイトル、`true` |
| `data-screenshot-preview` / `data-screenshot-preview-title` / `data-screenshot-use` | ダイアログのプレビューで、候補の画像の状態、デバッガが特定したウィンドウのタイトル、候補を確定するボタン | `captured` / `noWindow` / `minimized` / `noFrame` / `unavailable` / `noProcess` / `pending` / `none`、テキスト、ボタンを識別する属性 |
| `data-watch-draft` | Values の Inspect の入力欄にある `Watch` ボタン（入力した式を追加） | ボタンを識別する属性（`data-pending` を併用） |
| `data-screenshot-state` / `data-screenshot-tick` | `Screen` と `Plugin Track` の表示内容（画像、LIVE での撮影状態、画像がない理由）、該当する tick | `frame` / `capturing` / `minimized` / `notCovered` / `invalid` / `noIntent` / `noRun` / `beforeFirst` / `notIncluded` / `unreadable`（撮影済みだが読み取れない）/ `unavailable`（LIVE でデバッガが撮影できない）、整数 |
| `data-track` | Timeline のトラックの種別 | `activity` / `hits` / `screenshot` |
| `data-badge` | 丸いバッジの種類（CSS でこの値に応じて色を指定） | `waited` / `unbound` / `terminated` / `new` / `live` |
| `data-feedback` | Watch Expression のコンパイル結果 | `accepted` / `parseError` / `unknownVariable` / `typeUnresolved` / `error` |
| `data-source-authority` / `data-source-drift` | 表示中のソースの取得元、ビルド時と現在のディスク上のソースの照合結果 | `snapshot` / `disk`、`none` / `modified` / `unreadable` |
| `data-source-unavailable` | デバッガが Code に行を表示できない理由（利用者がファイルを選択していない場合は属性なし） | `projectNotAvailable` / `notFound` / `unreadable` / `empty` / `unlocatable` |
| `data-method-selected` | Code のガターの境界にあるバーが示す、関心のメソッド内での行の位置（メソッドの範囲外の行には属性なし） | `start` / `body` |
| `data-held` / `data-held-kind` | Code の行とセグメントで、停止中のスレッドの有無、表示色を決める停止の種類（無期限に停止中のスレッドが 1 つでもあれば無期限） | `true`、`infinite` / `finite` |
| `data-held-mark` / `data-held-threads` | 各ペインに共通の停止中のアイコンごとの停止の種類、スレッド数 | `infinite` / `finite`、整数 |
| `data-held-infinite` / `data-held-finite` | Explorer、Methods、観測セットの各行とステータスバーのルート要素での、無期限または有限時間の停止中のスレッド数（0 の場合はステータスバーだけに属性あり） | 整数 |
| `data-waited` / `data-waited-ms` / `data-waited-intensity` | 直近の tick の範囲で待機があった文（Code の行とセグメント、Values のルート要素）、待機時間、待機した tick と表示中の tick の近さに応じた表示の濃さ | `true`、整数、1〜10 |
| `data-unbound-count` | ノードごとに集計した Unbound と Invalid の合計件数 | 整数 |
| `data-run-running` / `data-run-focused` / `data-run-candidates` | Explorer の run の行で、run が実行中かどうか、関心の run かどうか、後継の run を特定できない場合の候補数（見出しのみ） | `true` / `false`、`true` / `false`、整数（0 または 2 以上） |
| `data-run-incomplete` / `data-display-lag` / `data-run-badge` | Explorer の run の行で、記録の欠損の有無、表示用データの更新の遅れ、バッジの種類 | `true`、`behind`（次の tick で再取得）/ `notCatchingUp`（再取得にも続けて失敗）、`ambiguous` / `displayLag` |
| `data-pending` | 要求の処理中 | `true` |
| `data-inspect-status` / `data-eval-status` | Inspect の応答の状態、値ツリーの評価状態 | `pending` / `failed`、`EvaluationStatus` の値の名前 |
| `data-status` | ステータスバーの項目（件数は `data-config-count`、`data-held-infinite`、`data-loss`、`data-incomplete-runs`、`data-notice-count` に記録） | `set` / `placeWaiting` / `statement`（関心の文の行）/ `policiesFailed`（関心の規則が機能していない間のみ）/ `runs` / `config` / `held` / `requestProblem` / `usage` / `usageBack` / `loss` / `notices` |
| `data-row-kind` / `data-lost-*` | Trace Log の行の種類、lost 行が示す欠損の範囲 | 行の種類の名前、整数 |
| `data-row-target` | Trace Log の hit と wait の行で、場所だけを選択するクリック領域（ほかの部分をクリックするとその行の tick に固定） | `place` |
| `data-cursor` | Trace Log のシークカーソルの行（関心の tick 以前の最後の出来事の行） | `true` |
| `data-order` / `data-order-toggle` | Trace Log のルート要素にある並び順、ヘッダーのバーにある並び順の切り替えボタン | `tree` / `time` |
| `data-tree-depth` / `data-node-id` / `data-closed` / `data-node-mark` | Trace Log のツリー内での行の深さ（ルートは 0）、節の行の節番号、節の開閉状態、節のアイコン | 整数、整数、`true` / `false`、`orphan` / `loopUnanalyzed` |
| `data-node-kind` | Trace Log の節の行の先頭にある、節の種類を示すアイコン | `method` / `iteration` |
| `data-fold-count` / `data-row-action` | Trace Log で 1 行に折りたたんだ節の数、行内でクリックできる操作（Values の行では `more` で操作メニューを開き、`reread` で再取得） | 整数、`expand`（hit の値の展開）/ `toggle-node`（節の開閉）/ `toggle-locals`（展開した hit の `Locals` グループの開閉、グループの行は `data-var-group="locals"`） |
| `data-no-watch` | Trace Log の hit 行と Code の行の右側で、hit はあるが式がない場合に値の代わりに表示するテキスト（Code では今のセットにも式がない場合のみ） | テキストを識別する属性 |
| `data-watch-gap` / `data-watch-gap-note` | Values の式の行と Code の行の右側の値で、hit の記録と今のセットが一致しない式、Values の行に添える説明 | `notRecorded` / `notWatched`、テキストを識別する属性 |
| `data-watch-popover` / `data-watch-local` / `data-watch-expression` / `data-watch-input` | 式を選択するポップアップ、`Locals` の行（`data-selected` は変数名と同じ式の有無）、変数名 1 つだけではない式の行、式の入力欄 | ポップアップを識別する属性、名前、式、入力欄を識別する属性 |
| `data-var-group-head` / `data-watch-empty` / `data-before-hit` | Values のグループの見出し、式がないときの 1 行、値がなく名前だけを表示する行（未実行の文、デバッグ対象が `Locals` を取得しなかった hit、hit に記録がない式） | `watch` / `locals` / `inspect`、テキストを識別する属性、`true` |
| `data-locals-not-recorded` | デバッグ対象が `Locals` を取得しなかった hit を示すテキスト（Values の `Locals` の見出し、Trace Log で展開したツリーの 1 行） | テキストを識別する属性 |
| `data-origin` | Values の行と Trace Log に表示する値の取得元 | `watch-expression` / `local` / `inspect` |
| `data-fresh` / `data-after-focus` | Trace Log の行と関心の tick との差（経過を示すマーカーの表示中のみ）、関心の tick より後の行かどうか | 0〜9、`true` |
| `data-selected`（Trace Log の行） | 関心の節または関心の hit の行 | `true` |
| `data-column` / `data-column-header` | Trace Log の行の列、列の見出し | `time` / `tick` / `thread` / `project` / `place` / `method` / `statementId` / `values` |
| `data-trace-columns` / `data-column-choice` | Trace Log の列見出しの行、表示設定のポップアップで表示と非表示を切り替える列（選択状態は `data-selected`） | 行を識別する属性、列名 |
| `data-view-options` / `data-view-option` / `data-view-action` | 表示設定のポップアップの対象ペイン、選択項目、クリックで実行する操作（見出しの `⋯` は `data-pane-action="viewOptions"`） | `code` / `traceLog`、`inlineValues` / `columns`、`autoFitPlaceWidth` |
| `data-place-width` / `data-same-place` | Trace Log の Place 列の幅を調整するハンドルで幅を手動で固定したかどうか、時刻順で直前の行と同じ文を示す行かどうか | `auto` / `fixed`、`true` |
| `data-focus-node` / `data-focus-hit` | ステータスバー、Timeline、Values での関心の節の番号と関心の hit（出来事の番号または `true`） | 整数、`true` |
| `data-hit-step` | Values で同じ文の hit に移動するボタン（ヘッダーの前後の hit への移動、値の記録がない場合の最後に値を記録した hit への移動） | `previous` / `next` / `lastRecorded` |
| `data-crumbs` / `data-crumb` / `data-narrowed` | Trace Log の絞り込み用パンくずリストの種類（`set` / `place`）、階層、絞り込みに含む階層（選択中の階層は `data-selected`） | 階層は `all` / `set` / `project` / `file` / `method` / `statement` |
| `data-place-depth` / `data-set-filter` | Trace Log のルート要素にある、場所による絞り込みの深さと、今のセットで絞り込んでいるかどうか | `all` または階層名、`true` / `false` |
| `data-place-form` | Trace Log の hit と wait の行での場所の表示形式 | `full` / `line` |
| `data-values-state` | Values の状態（値がない理由を含む） | `ValuesState` の値の名前（`noStatement` / `noTracepoint` / `noHit` / `unknown` / `notRecorded` / `notInRecording` / `outsideRecordedRange` / `statementNotInMap` / `recorded`） |
| `data-tick-from` / `data-tick-to` / `data-cursor-tick` | Timeline のルート要素にある可視範囲の始点と終点、表示中の tick | 整数 |
| `data-scale` / `data-following` / `data-hits-unit` | Timeline の 1 列あたりの tick 数、右端に追従しているかどうか（スクロール用の一時的な状態で、固定中は属性なし）、下段の単位 | 整数、`true` / `false`、`statement` / `method` / `file` / `project` / `none` |
| `data-seekable` / `data-timeline-action` | 利用者が Timeline をクリックして tick を固定できるかどうか（終了した run の LIVE では保持範囲の記録を読み取れない）、右端の操作（固定中のみ使用可能） | `true` / `false`、`latest` |
| `data-track` / `data-max` / `data-empty` | Timeline のトラックの種類、縦軸の最大値、トラックが空かどうか | `activity` / `hits` / `screenshot`、整数、`true` |
| `data-screenshot-tick` / `data-screenshot-state` | `Screen` と `Plugin Track` のサムネイルに表示中の `Screenshot Frame` の tick、画像がない理由（「`data-*` の語彙」） | 整数、同じ表の撮影状態の値 |
| `data-sample` / `data-ruler-tick` / `data-timeline-click` | Timeline の棒の列番号（保持範囲の先頭からの位置）、目盛りの tick、クリックを受け付ける領域 | 整数、整数、領域を識別する属性 |
| `data-marker` / `data-tick` / `data-to-tick` | Timeline のマーカーの種類と tick（範囲を指定するのは `loss` のみ） | `waitStart` / `waitEnd` / `setSwitch` / `loss` / `freeze` / `runStart` / `runEnd`、整数 |
| `data-boundary` | Timeline で保持範囲の先頭の境界を示す対象の層 | `activity` / `trace` |

次の項目は、表の属性の補足である。

- **ツールバー**: 利用者は `live` と `recordings` のボタンで参照先を選択する。デバッガは、Freeze のボタンに `data-pending` も設定する。
- **Recordings の行**: 利用者が行をクリックすると、デバッガはその Recording を開く。デバッガは、読み込み済みの行を `data-opened` で、表示中の行を `data-viewing` で示す。利用者は、デバッガが書き込み中の Recording を開くことはできないが、書き込みが完了すれば開くことができる。
- **Recordings の欠損**: デバッガは、サイズが大きすぎるなどの理由で Freeze の対象から除外したプロジェクトがある場合に欠損のアイコンを表示する。保持範囲に記録がなかったプロジェクトについては、アイコンを表示せず、ツールチップだけに記載する。
- **ステータスバーの件数**: `data-incomplete-runs` は、記録が完全でない run の数を表す。終了通知なしで切断した run も数える。デバッガは、この数を `loss` の件数には加えない。
- **関心の規則**: デバッガは、`data-failing-policies` に、機能していない規則の名前を空白で区切って設定する。規則の名前は `runFollow`、`seek`、`focusUrl`、`focusNode`、`focusPlace` である。
- **ステータスバーの関心**: デバッガは、関心の節と hit を関心の表示領域の属性に設定するが、テキストには表示しない。

`data-notice` の種別名は次のとおりである。

- **`Notice`**: デバッガは `Kind` の名前を使う。値は `observationConfigurationRejected`、`registrationRejected`、`observationNotRecorded`、`internalInconsistency` である。
- **状態型**: 種別名は `sourceDrift`、`outsideRecordedRange`、`traceUnknownRange`、`persistenceLoadFailed`、`persistenceSaveFailed`、`projectKeyMissing`、`buildSnapshotMissing`、`buildSnapshotStateUnknown`、`screenshotIndexUnreadableLines`、`recordingLimitReached`、`recordingListStale` である。
- **ペイン内の一時情報**: 種別名は `requestFailed`、`watchExpressionDuplicate`、`recordingOpenFailed`、`recordingDeleteFailed`、`renderFailed`、`focusLinkUnresolved`、`pinReleased` である。

### Recording モードでの扱い

- **観測設定**: Recording モードでは、デバッガは Code のガターに値の記録と待機の設定を示すアイコンを表示しない。現在の観測設定を記録当時のコードに重ねると、利用者が両者の不一致に気づかないおそれがあるためである。
  - 利用者は、Recording から観測設定の変更を要求できない。デバッガは、デバッガ全体の情報を扱う Observation Sets とステータスバーにだけ観測設定を表示する。
  - デバッガは、Recording の run やプロジェクトを表示する Code、Explorer、Values では、対応付けの問題やコンパイルの拒否を示すアイコンを表示しない。設定操作の拒否（`observationConfigurationRejected`）やキーの欠落（`projectKeyMissing`）を示す通知バーも表示しない。
  - デバッガは、観測設定の問題を Observation Sets の行と通知バー、ステータスバーの `config` と `notices` に引き続き表示する。
  - デバッガは、時間の位置ではなく参照先に応じて、観測設定とその問題を表示するかどうかを決める。LIVE では tick を固定している間も、観測設定のアイコンと設定に関する問題を表示する。同じ run の同じビルドでは、観測設定とその判定結果は特定の tick に対応しないためである。
- **観測事実**: デバッガは、LIVE と Recording のどちらでも、tick T の時点までの記録を集計し、Heatmap の濃淡、インライン最新値、held、待機時間が有限の `WaitPoint` での待機を同じ形式で表示する。
  - デバッガは、有限時間の待機を held と同じく観測事実としてコードに重ねて表示する。待機の事実を示すマーカーと、ガターで待機の設定を示すアイコンは別のものである。
- **デバッガ全体の問題**: 利用者が Recording を表示している間もデバッガは動作を続ける。そのため、デバッガはモードにかかわらず、デバッガ全体に関する状態型の問題と `Notice` を表示する。
- **Recording の内容に関する問題**: デバッガは、Recording の内容に関する問題を「事実の列」に分類する。利用者は、軸 2 で示した通知バーやアイコンから問題の詳細を確認できる。
  - **Build Snapshot の欠落**: デバッガは、Code に該当するファイルの行を表示せず、通知バー `buildSnapshotMissing` だけを表示する。表示条件は、ビルド時のソースがなく、現在のディスクからソースを読み取るための基準フォルダもないことである。デバッガは、この判定にモードを使わない。
  - **プロジェクトの読み取り失敗**: デバッガは、Explorer のプロジェクトノードにアイコン `data-unreadable` を表示し、ツールチップに理由を表示する。Trace Log の先頭の行にも問題を表示する。ノードには子がなく、利用者がクリックしてもデバッガは関心を変更しない。
    - 読み取りに失敗するのは、ファイルがない場合、サイズが大きすぎる場合、ファイルが壊れている場合、保存先が Recording の外を指す場合、Map がないか壊れている場合である。
  - **節の記録の読み取り失敗**: デバッガは、Explorer の run の行に欠損のアイコンを表示し、ツールチップに理由を表示する。Trace Log では、先頭の行に問題を表示し、親の記録がない節の下に hit を表示する。
    - 読み取りに失敗するのは、節のファイルが大きすぎる場合、壊れている場合、別の run のファイルである場合、保存先が Recording の外を指す場合、デバッガが読み取れない行がある場合である。
  - **`gaps`**: デバッガは Timeline に境界を表示する。
- **Recording の目次**: 目次（`recording-info.json`）がない場合、壊れている場合、形式が古い場合、デバッガは目次を読み取れない。デバッガは、Recordings の一覧の行に名前と理由だけを表示する（`data-recording-unreadable`）。利用者はその行から Recording を開くことができない。デバッガは、目次の読み取り失敗をディスクの現在の状態として扱うため、ランプに分類する。
  - デバッガは目次を最後に書き込む。そのため、デバッガ自身が書き込み中の Recording については、読み取りの失敗ではなく、書き込み中であることを表示する（`data-recording-writing`）。
  - 一覧の再読み込みの要求が重なった場合、デバッガは後の要求の結果を採用する。再読み込みに失敗した場合は、一覧が最新でない可能性があることを通知バー `recordingListStale` に表示する。次に再読み込みに成功すると、デバッガは通知バーを非表示にする。
