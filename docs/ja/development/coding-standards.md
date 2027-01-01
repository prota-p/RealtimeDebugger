# コーディング規約

この文書は、RealtimeDebugger のすべてのコードに共通する規約を定める。UI（`src/UI` とホスト）に固有の規約は [coding-standards-ui.md](coding-standards-ui.md) に記載する。

## 命名規則

開発者は、Microsoft の標準の命名規則である [.NET の名前付けガイドライン](https://learn.microsoft.com/ja-jp/dotnet/standard/design-guidelines/naming-guidelines) に従う。

- **共通の実装**: 開発者は、public メソッドの各オーバーロードが処理を委譲する共通の private メソッドに、接尾辞 `Core` を付ける。開発者がこの呼び出しを意図しない再帰呼び出しと誤解しないようにするためである
- **用語**: 開発者は、用語集 [ubiquitous-language.md](../concepts/ubiquitous-language.md) に定める英語の正式名称を組み合わせて型名を付ける。用語集にない概念は、コードを書く前に用語集に追加する
- **ドメイン層の役割別の接尾辞**: 接尾辞の使い分けは [layer-policies.md](layer-policies.md)「ドメイン層の構成ポリシー > 命名規約」で定める。`Repository` は役割を表すが、`Registry`、`Buffer`、`Cache` は特定の役割を表さない一般語である。この節では型名の形式だけを一覧に示す
- **境界による違い**: 開発者は、接頭辞も接尾辞も付けない語（`Process`、`Project`、`Trace` など）の意味を全体で統一する。境界による違いは接頭辞か接尾辞で表す

### 型名の形

| 形 | 意味 | 例 |
|---|---|---|
| `ObservedXxx` | デバッガが扱う観測対象。デバッグ対象内の実体（`ProjectRuntimeInstanceBase` の派生型のインスタンス）とは異なる | `ObservedProcess`、`ObservedProject` |
| `XxxMap` | ソースコード、実行時の情報、パスの対応を示す静的な成果物 | `ProjectInstrumentationMap` |
| `XxxState` | スナップショットとは異なり、実行中に変化し続ける現在の状態 | `ProjectRuntimeState`、`RunState`、`FocusState` |
| `XxxSnapshot` | ある時点の状態を保存した不変の記録 | `ExecutionActivitySnapshot`、`ProjectObservationConfigurationSnapshot` |
| `XxxRecord`、`XxxEntry` | 不変のレコード（値オブジェクト）。`Record` は tick などの単位ごとにまとめた記録を、`Entry` は集合や設定の要素を表す | `TraceTickRecord`、`TraceHitEntry`、`ScreenshotEntry` |
| `XxxMessage` | Protocol の通信契約に従って境界を越えて送受信するデータ。`XxxMessageConverter` が Domain の型との変換を行う | `ProjectRegistrationMessage`、`ObservationTickMessage` |
| `XxxRepository` | 集約の検索と記録を担う型。開発者は要素が集約の場合にだけこの接尾辞を使う | `ProcessRepository`、`ProjectRuntimeRepository` |
| `XxxRegistry`、`XxxBuffer`、`XxxCache` | 順に、キーで検索できる記録の管理、データの一時保存、派生値の保持を表す一般語。特定の役割を表さないため、開発者は集約ルートにも集約の内部部品にも使える | `TracepointRegistry`、`TraceEventBuffer`、`LatestTraceValueSnapshotCache` |
| `XxxStore` | 成果物や事実の保存先 | `BuildSnapshotStore`、`ObservationStateStore` |
| `XxxFacade` | 境界を越える複雑な処理を隠蔽する単一のインターフェース | `InstrumentationFacade`、`AssemblyInstrumentationFacade` |
| `XxxPane`、`XxxProjection`、`XxxRow` | 順に、UI 層のペイン、投影（純関数）、投影が返す行。詳細は [coding-standards-ui.md](coding-standards-ui.md)「UI 層（Blazor コンポーネント） > フォルダと命名」に記載する | `ScopeTreePane`、`ScopeTreeProjection`、`TraceLogRow` |

### Boundary Context ごとの見え方

| Boundary Context | 推奨する名前と形式 |
|---|---|
| Observation | `ObservedXxx`、`XxxState`、`XxxStore`、`XxxRepository`、`XxxRegistry` |
| Instrumentation | `ProjectRuntimeInstanceBase`（Transformation が生成する Runtime Instance の基底型）、`ProjectRuntimeState`、`Emit`（一連のメソッド名に使い、型名には使わない）、`XxxBuffer`、`XxxRegistry` |
| Protocol | `XxxMessage`、`IProtocolMessage`、`IEnvelopeCodec` |
| Transformation | `XxxPlanner`（計画の作成）、`XxxLocator`（変数の位置の特定）、`XxxWeaver`（Cecil による計画の適用）、`XxxDecoder`（メタデータの読み取り）。Transformation はビルド時に処理を行い、Protocol の `ProjectInstrumentationMap` を生成する |
| Debugger UI | `XxxPane`、`XxxProjection`、`XxxRow`、`XxxState` |

### 避けたい形

| 形 | 理由 |
|---|---|
| `XxxContext` | `Boundary Context` と混同しやすいため、開発者はランタイムやドメインの型には使わない。BCL の `SynchronizationContext` などは対象外である |
| `XxxInfo` | 名前からは、対象の記述と状態を区別できない |
| `XxxMetadata` | 名前からは、どのような成果物か分からない |
| `XxxTracker` | 開発者は、内部状態の変化を時系列で追跡する補助部品にだけ使い、ドメインの型や境界を越えて使う型には使わない |
| `Client` | 開発者は、`Protocol/Transport/` の `IWebSocketClient` などの通信クライアントにだけ使い、製品のエントリポイントには使わない |
| 単独の `Configuration` | 名前からは設定の対象が分からないため、開発者は観測設定を `ObservationConfiguration`、モジュールの動作設定を `XxxOptions`（`Config/` に配置）、画面の表示設定を `XxxViewOptions` と呼び分ける |

アナライザーは、Domain 層の型名に `XxxContext`、`XxxInfo`、`XxxMetadata` を使うとエラーを報告する（`Arch.Naming.AvoidedShapes`）。

### 型名を付けるときの確認

- 開発者は、型名に使う語が用語集の英語の正式名称に含まれることを確認する。含まれない場合は、先に用語集に追加する
- 開発者は、型名が「型名の形」の表のいずれかに該当し、「避けたい形」の表に該当しないことを確認する。新しい形式を使う場合は、「型名の形」の表に追加する
- 開発者は、変化し続ける状態には `State`、ある時点の状態には `Snapshot`、単位ごとにまとめた記録には `Record` を使っていることを確認する

---

## データ構造の選択

- **状態の表現**: 開発者は、疎な状態をジャグ配列（`T[]?[]` など）で表さない。配列の意図が分かりにくく、呼び出し側にも null の判定が必要になるためである。開発者は、疎な状態には `Dictionary` を、密な状態には専用の型かビットバッファを使う。例えば、Trace Value のインスタンスのキャッシュでは、子オブジェクトを明示的に定義してデータの構造を表す
- **外部に出力する文字列**: 開発者は、`.rtd/` のファイルと Control API で行の種類、理由、状態を表す項目に、文字列定数ではなく列挙型を使う。項目の型が列挙型でないと、アナライザーが値を特定できず、値ごとの XML ドキュメントの記載漏れを検出できないためである
  - デバッガは列挙値の名前を camelCase で直列化する。開発者は、出力する文字列がこの名前と異なる場合だけ `JsonStringEnumMemberName` を使う。出力する文字列が Domain の列挙型と同じ場合は、その型を使う。異なる場合は、フォーマッターと同じ場所に別の列挙型を定義する
  - ファイルの読み込み時に未知の文字列がある場合、`ExternalVocabularyEnumConverter` は、列挙型に `Unspecified` があればその値に変換し、件数や区間の境界を保持する。なければ、デバッガはその行を読み取れない行として扱う
  - デバッガは、利用者や AI エージェントが入力する設定ファイルや Control API の要求では、各項目を文字列として受け取って検証する。項目ごとに拒否の理由を返すためである

---

## メソッド本体の書き方

開発者は、条件の判定がなく、処理の委譲か単純な `return` だけを行うメソッドやプロパティを、式形式の本体（`=>`）で 1 行に書く。

- **対象**: 本体は 1 つの `return X;` または 1 回の呼び出しだけで、条件分岐、null の判定、ログ出力、例外処理を含まない。例えば、別のクラスに処理を委譲するメソッドや、フィールドの値をそのまま返すプロパティが該当する
- **対象外**: 開発者は、分岐、検証、ログ出力、例外処理のいずれかを行うメソッドや、複数の文を含むメソッドを無理に 1 行にまとめない
- **理由**: オーケストレーターや Facade など、処理を委譲するだけのメソッドが多いクラスでは、`{ return ... ; }` を 3 行ずつ繰り返すとコードが読みにくくなるためである。また、`=>` の式に条件分岐を追加しにくいため、判定が必要になったことが、開発者が判定処理を委譲用のメソッドから分離するきっかけにもなる

```csharp
// Good: 判断のない単純委譲
public ObservedProcess? GetProcess(Guid runId) => _processRepository.GetByRunId(runId);

// Bad: 判断を持つのに expression-bodied に圧縮しようとする
public Task DoAsync(int id) => id > 0 ? _service.RunAsync(id) : Task.CompletedTask; // 分岐はブロック本体で書く
```

開発者は、DI コンテナだけがインスタンスを生成する `internal` 型のサービスやオーケストレーターには、原則としてプライマリコンストラクタ（`class Foo(IBar bar)`）を使う。引数の値は `private readonly _x = x;` のように明示的に宣言したフィールドに代入する。ガード節が必要かどうかは、「ログ・例外ポリシー > コンストラクタの引数 null ガード」の層ごとの方針に従って判断する。

---

## コメント方針

開発者は、コードで表現できることをコードで表す。コメントがなくてもコードや公開契約を同じように理解できる場合は、コメントを書かない。

- **インラインコメント**: 開発者は、コードからは分からず、変わりにくい実装上の理由だけを書く。例えば、制約、不具合の防止策や回避策、性能上の理由が該当する。開発者は処理手順や識別子の言い換えを書かず、テストの準備、実行、検証の手順も説明し直さない
- **XML ドキュメントコメント**: 開発者は `public` API の契約を 1～2 行で書く。自明な API、単純な DTO、標準的な CRUD 操作では省略する。`internal` や `private` の場合は、名前と型で表せない制約があるときだけ書く
- **Domain の役割タグ**: 開発者は、Domain 層のトップレベルの型には、アクセス修飾子にかかわらず、1 行の `<summary>` と役割タグの属性を付ける。役割は要約には書かない。属性の規則は [layer-policies.md](layer-policies.md)「役割タグ規約」に記載する
- **理由の詳細**: 開発者は、理由が長い場合、コードには要点だけを書き、詳細と再評価の条件は該当する規則を定める文書に書く。設計の説明は `<remarks>` に書かない
- **長さ**: 開発者は、連続する `//` のコメントを 4 行以内に収める。`.razor`、`.css`、`.js` のコメントにも同じ行数の上限を適用する。`///`、タグ、空白を除いた文字数の上限は、`<summary>` が 400 字、`<remarks>` が 800 字である（`Arch.Comments.ShortComments`）。開発者は、上限を超えたら言い換えを削り、理由は文書に書いて節名で参照する。`<summary>` の詳細は `<remarks>` に移す
- **量**: 開発者は、各モジュールとテストについて、コードの文字数に対するコメントの文字数の比率を現在の値より増やさない。文字数には空白を含めない。比率が下がったら上限も下げる。新しいモジュールの上限は 48% である（`Arch.Comments.VolumeBounded`）
- **文書との重複**: 開発者は、コメントには要点と文書名「見出し」だけを書き、文書と同じ文を書かない（`Arch.Comments.NotCopiedFromDocuments`）
- **型名の参照**: 開発者は、XML ドキュメントの本文で型を指定するときは `<see cref>` を使う。コンパイラが型の存在を確認でき、改名時に参照も更新できるためである。用語集の英語の正式名称と同じ語は用語として書いてよい。参照できない型は言い換えるか `<c>` で書く（`Arch.Comments.TypeNamesByCref`）
  - 自動検査の対象は `ObservedProject` のように 2 語以上を組み合わせた名前である。`Entry` のように 1 語の名前は一般の英単語と区別できないため、開発者が確認する
- **External Shape**: 開発者は、利用者や AI エージェントが項目名で読み取る JSON の形を表す型と、その各項目の型に `[ExternalShape]` を付ける。項目と値の意味は、各型の XML ドキュメントに 1 件 200 字以内で書く。位置指定のレコードには `<param>`、プロパティと列挙値には `<summary>` を使う。説明はコメントの比率に含めない（`Arch.ExternalShape.Marked`、`Arch.ExternalShape.Documented`、`Arch.ExternalShape.ShortMemberDocs`）
- **テスト**: 開発者は、フィクスチャ、同期、テストダブルなどの仕組みについて、コードから分からない採用理由だけを書く。テストの目的と期待結果はテスト名とアサーションで表す
- **来歴**: 開発者は、決定の時期や作業の履歴を Git で管理し、コメントにはコードから分からない理由だけを書く。未解決の課題はバックログの ID（`B123`）で参照する
- **統制の診断を無効にする理由**: 開発者は、`#pragma warning disable RTD…` と同じ行か直前の行に、規則の例外とする理由を `//` で書く（`Arch.Comments.SuppressionHasReason`）
- **文書の参照**: 開発者は、理由の詳細を記載した箇所を `文書名「見出し」` の形式で参照する。文書名には、現在の規則を定める文書の中で一意のファイル名か、リポジトリのルートからのパスを使う（`Arch.Docs.CommentReferencesResolve`）
- **言語**: 開発者は、コードのコメント、XML ドキュメントコメント、製品やツールが出力する文字列を英語で書く。文書の見出しを参照する「」の中は、原文どおり日本語で書く。テストの入力と期待値に使う文字列は検査の対象外である（`Arch.Comments.English`）

---

## ログ・例外ポリシー

### 基本方針

| 層 | ロギング | 例外処理 |
|---|---|---|
| **Domain** | 禁止 | 原則として `try-catch` は使わず、前提条件の違反や不正な状態を検出した時点で標準例外をスローする |
| **Infrastructure** | 原則なし | 外部技術との境界で失敗の表現を統一するだけで、記録の要否は判断しない。予想できる失敗は種類を明示した結果で返し、予想できない失敗は例外をスローする |
| **Application** | ログ出力を集約する | 例外を捕捉し、回復、処理の継続、再スローのいずれかを行う。事実を破棄して処理を続ける場合は欠損を記録する |
| **Public / Composition** | 最小限 | API 契約に合わせた変換、利用者への応答、最終処理だけを行う |

Domain 層で `try-catch` を使えるのは、**観測を継続するために例外を捕捉する場合だけ**である。観測処理の失敗によって利用者のコードの実行や TraceHit の取得全体を中断しないというドメインの規則を実装するためである。例えば、`ProjectRuntimeState` の `PublishLatestSnapshotSafely` と `TraceValueInspectionService` の `ReadMembers` は、すべての例外を捕捉する。開発者は該当箇所に理由をインラインコメントで書く。

### 事実を破棄するときは欠損を記録する

デバッガやデバッグ対象は、処理を続けるために事実を破棄したり、読み飛ばしたり、既定値で代用したりする場合、ログの出力だけでなく、問題の種類に応じて欠損を記録する。対象は、デバッガによる tick の処理、session への書き込み、Recording の読み込みと、デバッグ対象による送信である。
記録の原則は [recording.md](../reference/recording.md)「記録の保証: 欠損した範囲は必ず記録する」に記載する。デバッガは、画面表示だけでなく記録先の決定にも、[ui/problems.md](../reference/ui/problems.md)「軸 1: 種類」の分類を使う。

- **事実の列**: デバッガは、tick の範囲に対応する欠損を `ObservationLossEntry` として記録し、trace-log の `lost` 行、Flight Recorder、`/records` に含める。run 全体の欠損は run の `Unrecorded`、run-info、`/api/runs` に含める
  - Recording の読み込み時には、デバッガは `OpenedRecordingProject` に読み取りの成否と読み取れなかった行数を記録する。`OpenedRecordingRun` には節の記録を読み取れたかどうかを記録する
- **ランプ**: デバッガは、設定の永続化の失敗や撮影の区間などを現在の状態を示す項目に記録する。条件が変わると、その状態は解消する
- **ベル**: デバッガは `Notice` を発行する。RealtimeDebugger 内部の不整合だけが原因となる問題は、細かく分類せず `NoticeStore.ReportInternalInconsistency` で報告する
- **run への記録と通知の区別**: `Application/Problems/` の `UnrecordedObservationReporter` だけが、欠損を run に記録するか `Notice` を発行するかを決める。呼び出し側は理由と宛先（プロセス、接続、run）を渡す。接続にプロセスの登録がない場合や、デバッガが対象の run をすでに保持していない場合は、`UnrecordedObservationReporter` が宛先と理由の組ごとに 1 回だけ `Notice` を発行する
- **ログの用途**: ログは開発者向けの補助情報であり、観測事実の記録先ではない。記録を読む利用者や AI エージェントはログを参照しない
- **記録とログ出力の順序**: 開発者は、catch 節と問題を記録するメソッドでは、最初の記録の後にログを出力する（`Arch.Recording.MarkBeforeLog`、RTD1803）。ログ出力で例外が発生しても記録が残るためである
- **処理の継続**: デバッガやデバッグ対象は、失敗しても全体を停止せずに処理を続けてよい。ただし、失敗後も処理を続けたことを記録する
- **失敗の種類**: 各層は、予想できる失敗を `ReadResult<T>` のように結果を区別できる型で返す。この型は、読み取りに成功した場合を `Read`、対象がない場合を `Missing`、読み取れない場合を `Unreadable`、上限を超えた場合を `TooLarge` で表す。各層は失敗を `null`、`false`、`default` で表さず、予想できる失敗には例外を使わない。結果を受け取った Application 層が記録先を決める
- **欠損の表現**: 開発者は、0、空、既定値、項目の省略で欠損を表さない。ファイルに書き込む処理は必須項目を省略せず、読み取る処理は欠けた必須項目を型の既定値で補わない。通信には値の有無を区別できる項目を使う
- **記録の例外**: 開発者が記録を省略できるのは、デバッガの停止中や Flight Recorder の保持範囲外など、記録の保証が及ばない場合と、安全のために内容を破棄して拒否したことを通知する場合だけである。発生頻度が低いことは、記録を省略する理由にならない
- **catch 節の検査**: Observation と Instrumentation の Application 層、Domain 層、Infrastructure 層、および UI の `State/` に、ログ出力だけで処理を終える catch 節があると、ビルドは失敗する（`Arch.Recording.NoSilentCatch`、RTD1801）
  - アナライザーが許可するのは、例外をスローする catch 節、問題を記録する処理を呼び出す catch 節、キャンセルだけを捕捉する catch 節、失敗の種類を明示した値を返す catch 節である。停止処理（`Dispose`、`DisposeAsync`、`StopAsync`）内の catch 節も許可する
  - アナライザーは、失敗時に `null`、`default`、`false` を返す処理を許可しない。呼び出し側が失敗と対象がない場合を区別できないため、開発者は失敗の種類を明示した結果を返す
  - 開発者は、記録先に直接書き込む処理に `[Governance.MarkSink]`（`MarkSinkAttribute`）を付ける。直接書き込む処理か別の記録処理を呼び出す処理には `[Governance.LeavesMark]`（`LeavesMarkAttribute`）を付ける。アナライザーだけが両属性を参照し、ビルドの成果物には属性が残らない。開発者は記録処理の名前を `Report…` で始めるが、値を生成する処理には型の命名規則を使う
  - `LeavesMark` を付けた処理は、直接書き込む処理か別の記録処理を呼び出す（`Arch.Recording.MarkPortReachesSink`、RTD1802）。フィールドへの書き込みや値の生成が問題の記録に当たるかどうかは構文だけでは判定できないため、開発者が直接書き込む処理の内容を確認する
  - 開発者は、検査を無効にするときは `#pragma warning disable RTD1801` に、問題の記録先や保証の対象外とする理由を書く。例には、停止時の後処理、購読者の失敗の隔離、デバッグ対象が送信できない失敗がある。Public 層や UI の部品は、失敗を上位層に伝えるか利用者に応答する役割を担うため、検査の対象外である

### ログの責務

- **出力する層**: 失敗の意味を最も正確に判断できる層だけがログを出力する。例えば、`Public / Composition` は、Application 層が記録した失敗を再び `Error` として出力しない。運用ログは主に **Application** 層が出力する
- **出力方法**: 開発者はログの出力に `ILogger` だけを使う。最外層のホストだけが出力先、ログレベル、書式を決める（`Arch.Logging.OutputIsOwnedByHost`）。ライブラリは出力先を作成しない。開発者が端末に直接出力できるのは、使い方や停止方法などログ以外の情報だけである。配置と例外は [host.md](../internals/host.md)「App（デバッガ）」に記載する

### Infrastructure の扱い

Infrastructure 層は、外部技術ごとに異なる処理を、上位層が扱いやすい形式に統一する。

- **許可する処理**: Infrastructure 層はキャンセルを正常終了として扱ってよい。クローズ、破棄、切断の際は、可能な範囲で後処理を行ってよい
  - Infrastructure 層は、低レベルの例外を、失敗の意味がより明確な例外に変換してよい
  - 開発者は、技術的な制約により必要な場合に限り、最小限の `try-catch` を使ってよい
- **禁止する処理**: Infrastructure 層は、例外を無視して処理を成功とみなしてはならない。業務上の判断に基づいて回復処理を行ってはならない。運用ログの記録を主に担当してはならない

### 標準例外の使い分け

| 条件 | 開発者が使う標準例外 |
|---|---|
| 引数に問題がある | `ArgumentNullException` または `ArgumentException` |
| 状態が不正である | `InvalidOperationException` |
| データが不正である | `InvalidDataException` |
| ファイルがない | `FileNotFoundException` |
| 要求された操作に対応していない | `NotSupportedException` |

### 独自例外

- **原則**: RealtimeDebugger では独自の例外型が必要になることはほとんどない。開発者は原則として標準例外を使い、独自の例外型の追加を最小限にとどめる。呼び出し側が例外型ごとに例外を捕捉して処理を分ける必要がある場合だけ、追加を検討する
- **`Infrastructure`**: 開発者は、低レベルの例外を別の例外でラップする処理を最小限にとどめる
- **`Application`**: 開発者は例外型を追加せず、失敗の種類を明示した値を返すか、「事実を破棄するときは欠損を記録する」に従って問題を記録する処理を呼び出す

### コンストラクタの引数 null ガード

開発者は、**誰がインスタンスを生成するか**に応じて、コンストラクタで引数の null を検査するかどうかを決める。検査には `?? throw new ArgumentNullException(nameof(x))` を使う。

- **検査を省略する型**: 開発者は、DI コンテナだけがインスタンスを生成する `internal` 型では検査を省略する。該当するのは、`AddSingleton` や `AddScoped` などで登録し、製品コードが直接 `new` しないサービスやオーケストレーターである。コンパイラが null 許容参照型の機能で呼び出し側を静的に検査するためである。テストが直接生成する場合も、引数はその場に書いたリテラルなので、開発者がレビューで問題を検出できる
- **検査が必要な型**: 開発者は、Domain 層の集約、エンティティ、値オブジェクトと、アプリケーションコードが直接 `new` する型では検査を省略しない。例えば、接続ごとに生成する `WebSocketMessageBroker` などの `public` API のコンストラクタが該当する。境界を越えて受け取るデータの不備を直ちに検出できるためである。これは「基本方針」の表の Domain の行に定める規則に対応する
- **判断に迷う場合**: 開発者は、DI コンテナとリテラルを引数に渡すテストコード以外に、その型を `new` する呼び出し元があるかを確認する。ほかに呼び出し元があれば検査し、なければ省略する
- **検査の書き方**: 開発者は、`?? throw` を使うと 1 行が長く読みにくくなる場合、`T` を返す `RequireNotNull<T>` などの拡張メソッドの利用を検討してよい。`ArgumentNullException.ThrowIfNull` の戻り値の型は `void` であるため、代入式には使えない

### ログレベル

| レベル | 用途 |
|--------|------|
| **Debug** | 開発時に必要な詳細情報。本番環境では出力しない |
| **Info** | 正常な処理の開始、完了、状態の変化 |
| **Warning** | 処理を継続できる異常。事実を破棄して処理を続ける場合は、欠損を記録してからログを出力する |
| **Error** | 処理の失敗 |

### 注意点

- 開発者は構造化ロギングを使い、`$"...{var}"` ではなく `"...{Name}", var` と書く
- 開発者は例外を再スローするときに `throw;` を使う。`throw ex;` では元のスタックトレースが失われるためである
- 開発者は空の catch 節を書かない。ただし、クローズ、破棄、切断などの際に可能な範囲で行う後処理は例外とする

### 移行方針

開発者は、新しいコードを書くときにこの規約に従う。規約に従っていない既存のコードは、そのコードを変更するときに修正する。

---

## 並行処理と非同期処理

並行処理と非同期処理の実装規約は、[coding-standards-concurrency.md](coding-standards-concurrency.md) に定める。要点は次のとおりである。

- **排他**: 開発者は、目的に応じて排他の方法を選ぶ。ロック用のフィールドには、保護する状態と保護しない状態をコメントで書く
- **キャンセルと停止**: 各メソッドは、受け取った CancellationToken を末端の待機処理まで渡す。開発者は、停止と破棄の処理を決まった順序で実装する
- **待たない非同期処理**: 開発者は、完了を待たずに開始する非同期処理を、タスクを追跡するなどの決まった方法で管理する。src のモジュールでは、すべての await に `.ConfigureAwait(false)` を付ける
- **時間と容量**: 開発者は、時刻と遅延に `TimeProvider` を使い、タイムアウトと容量の値をオプションか定数クラスにまとめる。バッファを追加するときは、バックプレッシャーの方針を選んで記録する
