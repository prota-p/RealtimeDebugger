# モジュールの配置と依存

この文書は、モジュールごとにフォルダの分け方と依存関係の規則を定める。[architecture.md](../internals/architecture.md) には、モジュールごとの責務、対象のフレームワーク、配布形態の一覧と、モジュール間の依存関係の図がある。Domain 層と Application 層の内部の規則は [layer-policies.md](layer-policies.md) に記載する。

## リポジトリの最上位と名前

最上位の 3 つのフォルダと依存の向きは [architecture.md](../internals/architecture.md)「リポジトリ構成」に記載する。この節では、依存の向きの例外と命名規則を示す。

- **依存の向き**: 例外は 2 つある
  - src の各モジュールは、ビルド時にだけ tests のアナライザーを読み込む。ビルドの成果物にはアナライザーを含めない
  - 統制テストは、文書に記載したサブコマンドを実装と照合するために、dev の `DevCli` を参照する
- **命名規則**: 開発者はプロジェクト名、アセンブリ名、名前空間に `RealtimeDebugger.*` を使い、フォルダ名にはその末尾の名前を使う。例えば、`src/Hosts/App` に対応するプロジェクト名は `RealtimeDebugger.Hosts.App` である。製品とテストを名前だけで区別できるように、テスト側の名前はすべて `RealtimeDebugger.Tests.*` で始める
  - App のアセンブリ名はコマンド名になるため、開発者は `RealtimeDebugger` を使う
  - 開発者は、Unity の規則に従って、IL の後処理の名前を `Unity.` で始める
  - 開発者は dev のツールの名前には接頭辞を付けない
- デバッグ対象は利用者のコードの代わりに使うため、開発者は名前に `RealtimeDebugger.` を付けず、用途に応じて命名する。例は `WorkloadApp`、`ConsoleSample` である
- 開発者は、テストが製品を外部から操作するためのコードを `tests/` に置く。対象は CDP、プロセスの起動、待ち合わせの処理である。`dev/tools` の CLI はこのコードを参照する

## Transformation（コード変換）

```
src/Transformation/
├── Public/                   # 公開API（AssemblyInstrumentationFacade: バイト列版とファイル版の 2 つの入口）
├── Application/              # 配線（計画 → Map への詰め替え → 適用 / ファイルの読み書き）、Conversion（計画 → Map）
├── Domain/
│   ├── Models/Planning/      # 計画の VO（InstrumentationPlan・VariableRoute・SignatureType 等）と DLL + PDB の読み口
│   └── Services/             # InstrumentationPlanner（文の選択・採番）、LocalsLocator、ProbeWeaver（Cecil）ほか
├── Infrastructure/           # ソースファイルの有無・参照アセンブリの型の確認、ビルド出力の書き出し（BuildOutput/）
├── Config/                   # 差し込み先のランタイム API の名前
└── Program.cs                # CLI エントリーポイント（MSBuild の targets から呼ばれる）
```

計画と適用の分け方は [code-transformation.md](../internals/code-transformation.md)「計画と適用の 2 責務」に記載する。公開 API が MSBuild の API やファイルの配置に依存しない仕組みは、同文書の「入力契約（ホスト非依存の担保）」に記載する。

## Instrumentation（計装・トレース実行側）

```
src/Instrumentation/
├── Public/                   # 公開API（InstrumentationFacade）
├── Application/              # アプリケーション層（DebuggeeRuntimeOrchestrator, ObservationDispatchLoop）
├── Composition/              # 部品の手組み（InstrumentationCompositionRoot が DebuggeeRuntimeGraph を作る。利用者のアプリへ DI コンテナを持ち込まない。接続先だけは環境変数 RTD_OBSERVATION_URL で上書きできる — テストハーネスと複数デバッガの並存用）
├── Domain/                   # ドメインモデル（ProjectRuntimeState 集約、TraceValues VO 群）
├── Infrastructure/           # インフラ層（Logger, Messaging, Expressions, Execution）
├── Config/                   # 設定オプション
└── build/                    # build 時連携設定
```

**依存パッケージ**: Instrumentation と、これに同梱する Protocol は、利用者のアプリのプロセス内で動作する。そのため、両モジュールが参照してよいパッケージは、BCL の機能を補うものと符号化に使うものだけである。統制テストが許可するパッケージの一覧を管理する（`Arch.Instrumentation.CarriesOnlyAllowedPackages`）。

Instrumentation は、利用者のアプリも使う可能性が高い一般的なライブラリ（Serilog、`Microsoft.Extensions.*`）に依存しない。ログ出力（`InstrumentationLog`）と部品の組み立てには、Instrumentation 内で必要最小限の処理だけを実装する。

## Protocol（共有基盤）

```
src/Protocol/
├── Messages/                 # protobuf 生成型 + 手書き partial + IProtocolMessage
│   └── Encoding/             # StatementFlagBuffer
├── InstrumentationMap/       # Map 型 + Serializer + ProjectStableKey 字句契約 + ファイル名
├── Transport/                # IEnvelopeCodec / WebSocket 通信基盤
└── Protos/                   # messages.proto（生成型の定義元）
```

- Protocol が .NET Standard 2.0 を対象とするのは、Unity などの制約のある環境でも動作するためである
- **Protocol には層ごとのフォルダ（Domain、Application、Infrastructure、Composition）がない**。Protocol は DI の設定や実行制御を含まないため、開発者は層ではなく契約の種類でフォルダを分ける

### 入場基準

開発者が Protocol に置けるものは、次の 2 種類だけである。

- **契約**: 契約はモジュール間で受け渡すデータを定義する。現在の契約には 2 種類ある
  - **通信の契約**: `Messages/` には、Instrumentation と Observation が WebSocket で交換する `XxxMessage` の型がある
  - **ファイルの契約**: `InstrumentationMap/` には、`Instrumentation Map` と、DLL に埋め込むビルドスナップショットの zip の形式（`SourceSnapshotArchive`）の定義がある
    - Transformation が `Instrumentation Map` を生成する。Instrumentation は gzip で圧縮した埋め込みリソースから読み取る。Observation は登録時に受信したもの、または Recording に同梱したものを読み取る
    - 永続化するフィールドを別の入力契約でも参照する場合、開発者はファイルの契約に共通の字句規則を含める
- **契約に従ってデータを送受信し、読み書きする仕組み**: これには `Transport/` のコーデックと WebSocket の通信基盤、`InstrumentationMap/` のシリアライザー、`Messages/Encoding/` のビット配置が該当する

開発者は、どちらにも該当しない型を、その型を使うモジュールに置く。複数のモジュールで共有することだけを理由に Protocol に置かない。`Shared` のように配置の基準がないフォルダには、互いに関係のない型が集まるためである。**型の役割を Protocol という名前で説明できない場合、開発者は配置先を見直す**。

Protocol は [layer-policies.md](layer-policies.md)「ドメイン層の構成ポリシー」に示す層の構成規則の適用範囲に含まれない。代わりに、[ProtocolArchitectureTests](../../../tests/Architecture/Protocol/ProtocolArchitectureTests.cs) の 3 つのテストが次の規則を検査する。

- 契約を定義する `Messages` と `InstrumentationMap` は、通信処理を実装する `Transport` に依存しない（`Arch.Protocol.ContractsNoTransport`）
- 2 つの契約は相互に依存しない（`Arch.Protocol.ContractsIndependent`）
- `Transport` は `ProtobufEnvelopeCodec` を除き、個々のメッセージの具象型に依存しない（`Arch.Protocol.InfrastructureNoConcreteMessages`）

開発者は XML ドキュメントコメントに役割タグを付けない。代わりに、**データを書き込む側と読み取る側、読み書きの規則を summary に明記する**。

## Observation（デバッガ側）

```
src/Observation/
├── Public/                   # 公開API（DebuggerHost）
├── Application/              # アプリケーション層
├── Domain/                   # ドメイン層（ObservedProcess, ObservedProject）
├── Infrastructure/           # インフラ層（WebSocketサーバー）
└── Config/                   # 運用の定数（timeout）
```

### Domain と Public の分担

この節では、ホストに公開する型を Domain 層と Public 層にどう分けるかを示す。

- **Domain の公開型は、事実と意図の値そのものを表す**。`DebuggerHost` は、これらの値をコピーせずにそのままホストに渡す（「UI（デバッガ UI）」）
  - 集約には `ObservedProcess` と `ObservedProject` があり、Trace の VO には `TraceHitEntry` や `VariableNode` がある。設定モデルには `ObservationSet`、`ObservationSetRow`、`AcceptedObservationConfiguration` がある
  - **開発者は、集約を公開する場合も、状態を変更する操作と内部状態を取得する操作を `internal` にする**。ホストが行えるのは読み取りだけである。Application 層だけが集約を生成、更新する。例は `ObservedProcess` の構築と `AddProject`、`ObservedProject.RecordActivityHit` である
- **開発者は Public 層に、ホストが使う API と、操作の結果、状態のコピー、外部向けの JSON 形式を表す型を置く**
  - ホストが使う API には `DebuggerHost`、`DebuggerHostOptions`、DI 拡張、コールバックがある
  - 操作の結果や状態のコピーを表す型には `ObservationConfigurationAcceptance`、`ObservationConfigurationBindingReport`、`ObservationConfigurationAppliedReport`、`ObservationConfigurationPersistenceState`、`ObservationConfigurationView` がある
  - 外部向けの JSON 形式には、Control API の要求と応答、設定の JSON 形式（`ObservationSetDocument` 系）がある。ファイルと HTTP で契約を共有するため、Domain のレコード型が変わっても JSON 形式を維持する必要がある。そのため、開発者は Domain の型を直接シリアライズしない
- **Domain で公開できるのは、Public 層の公開シグネチャから推移的に到達できる型だけである**（`Arch.Domain.PublicTypesReachableFromPublicSurface`）。読み取り側が派生型ごとに処理を分けるため、抽象型に到達できれば、その派生型も到達できる型に含める。開発者は到達できない Domain の型を internal にする。テストは `InternalsVisibleTo` を使う
- Domain の VO は、`ObservationSetRow.IsValidWait` のように値の範囲や字句に関する規則を定義する。Application 層は入力の検証時に VO の検証処理を呼び出す。開発者は値の契約を Public 層には置かない

## UI（デバッガ UI）

UI は Razor Class Library である。**UI には層ごとのフォルダ（Domain、Application、Infrastructure）がない**。開発者は UI の構成要素ごとにフォルダを分ける（「フォルダの依存の向き」）。内部構造は [ui-internals.md](../internals/ui-internals.md) に記載する。UI の構成と表示の意味は [reference/ui/overview.md](../reference/ui/overview.md) と [reference/ui/problems.md](../reference/ui/problems.md) で定める。

- **UI は `DebuggerHost` の公開 API だけを使って Observation にアクセスする**。この API を使えるのは 2 つのクラスだけである（`Arch.Ui.DebuggerHostIsTouchedOnlyByStoreAndRequests`）
  - 購読アダプタ `SharedObservationState` は事実を受信する。要求アダプタ `Requests/DebuggerRequestAdapter` は要求を送信する。どちらの方向にも契約とクラスが 1 つずつある
  - ペイン、投影、更新規則は `DebuggerHost` に依存しない。要求に対する応答の扱いは [ui-internals.md](../internals/ui-internals.md)「何をどこに書くか」に記載する
- **UI が依存してよい src のモジュールは `Observation` と `Protocol` の 2 つだけである**（`Arch.Ui.DependsOnObservationAndProtocolOnly`）
  - `Protocol` への依存を認めるのは、`DebuggerHost` の公開 API がファイルの契約である `ProjectInstrumentationMap` を返すためである。UI は Map を読み取らないとファイルの一覧も行の対応表も作成できない
  - ファイルの契約は変換器、デバッグ対象、デバッガの 3 者が共有するものであり、Observation の実装の詳細ではない。そのため、`Protocol` への依存は恒久的に認める
- **`DebuggerHost` の公開 API は、当面、Domain の集約（`ObservedProcess`、`ObservedProject`）を返す**。UI が行えるのは読み取りだけである（「Domain と Public の分担」）。ストアは値を受け取った時点でコピーする。これは Observation の公開 API の設計であるため、開発者は UI の都合だけで設計を変更しない
  - **再評価する条件**: 開発者は次のいずれかの場合に、スナップショットを表す DTO を返す設計を検討する
    - UI が、集約の複数の可変の状態を整合した組として読み取る必要があり、受信時のコピーではその整合性を保てない
    - 開発者が別の理由で Observation の公開 API を再設計する
- **UI は Protocol と同じく層の構成規則の対象外である**。UI は事実を所有せず、投影するだけの層である。層ごとにフォルダを設けても、ほとんど型を含まないフォルダが増えるためである。代わりに、開発者は [coding-standards-ui.md](coding-standards-ui.md)「UI 層（Blazor コンポーネント）」の規則に従う。統制テストは自動で検査できる規則を `Arch.Ui.*` で検査する
- **UI は Windows に依存しない**。開発者は、環境に依存するソースファイルの読み取り機能を `Public/` のインターフェースとして定義し、ホストが実装を注入する。WebAssembly での UI の実行には API をリモートで呼び出す層が別に必要なため、UI はこの実行形態に対応しない
- **`Public/` の役割はほかのモジュールと同じである**。開発者は、ライブラリの外部からホストが使う API を `Public/` にまとめる。コンポーネントは Blazor の慣行に従って `Components/` に置き、`Public/` へは移さない
- **開発者はホストが使う API だけを `public` にし、それ以外は `internal` にする**。テストは `InternalsVisibleTo` を使う
  - Razor が生成するコンポーネントは必ず `public` になるため、開発者は `[Parameter]` の型も `public` にする。Razor が `@inject` から生成するプロパティは `private` なので、注入する型は `internal` でよい。判断基準は [coding-standards-ui.md](coding-standards-ui.md)「UI 層 > 可視性」に記載する
- **開発者は `Eventing/` に、状態変更の通知と、通知を受けた処理をいつ、どこで実行するかを決める仕組みだけを置く**。何を計算するかは持たせない。事実、関心、投影、表示文字列、環境に依存する機能を扱う型は置かない。フォルダ名の意味が広く、関係のない型を置きやすいため、配置できる型を限定する
  - `StateChangeNotifier` は、ある購読者の例外がほかの購読者への通知に影響しないようにする
  - `RenderScheduler` は複数の要求をまとめ、レンダラーの処理 1 回あたりの再描画を最大 1 回に抑える
  - `PacedBackgroundWork` はペインの投影をレンダラーの外で 1 つずつ実行し、結果をレンダラー上で反映する。実行する場所は `IBackgroundRunner` が決める
- **開発者は `State/` の中を、事実と関心の 2 つのストアに分ける**。両者は有効期間と更新の主体が異なるため、同じ階層に並べない
  - 事実のストアは、共有部分と視点ごとの部分から成る。共有部分はシングルトンであり、観測スレッドが更新する。視点ごとの部分は Recording の断面と LIVE で固定した断面を保持し、その視点のレンダラーが更新する。関心のストアはウィンドウごとにあり、UI が利用者の操作に応じて更新する
  - `Arrangement/` の宣言は実行時に変化しないため、開発者は `State/` に含めない。選択中の並びは変化するため、`State/Arrangement/` に置く。選択中の並びはストアではなく、視点ごとに関心とともに保持する値である

### フォルダの依存の向き

UI のフォルダは層を構成し、上の層は下の層にだけ依存する（`Arch.Ui.LayersDependDownward`）。同じ層のフォルダは互いに依存しない。

| 層 | フォルダ | 置くもの | 下にだけ依存する理由 |
|---|---|---|---|
| 1 | `Components/` | `Layout/` には外枠と組み込みのペインの表、機能ごとのフォルダにはペインと部品、`Policies/` には描画せずに関心の規則を実行するペイン、`Shared/` には末端の部品、通知バー、アイコン、仮想化リストを置く | 描画処理がすべての下位層を使う |
| 2 | `Text/` | 表示文字列を提供する `IUiText` | 対象、操作、投影の結果、状態を文にする機能を描画処理だけが使うため、描画処理の直下に置く |
| 3 | `Operations/` | ウィンドウごとに 1 つある操作機能（操作対象、ポップアップ、操作の実行）と、操作の一覧を作る `Menus/` の純関数 | 操作対象の型が投影の用語を使い、操作の実行処理が状態を読み取る |
| 4 | `Projections/` | 2 つのストアの状態からペインの表示内容を求める純関数 | 投影が状態を入力とする |
| 5 | `State/` | 実行時に変化する状態。`Observation/` は run ごとの事実（共有部分はデバッガに 1 つ、断面を保持する部分は視点ごとに 1 つ）、`Focus/` は関心、`Arrangement/` と `View/` は選択した並びと表示設定、`Problems/` は失敗した要求を要求元のペインごとに扱う | 投影の型を使わない（表示設定の値の型は `State/View/` に置く） |
| 5 | `Requests/` | `Public/` の `IDebuggerRequests` を実装し、命令と観測設定の編集を `DebuggerHost` に中継する要求アダプタ | 投影の型を使わない |
| 6 | `Arrangement/` | ペインの並びの宣言（変化しないデータ） | ペインの型に依存しない（組み込みのペインの表は `Components/Layout/` にある） |
| 6 | `Public/` | ホストが使う DI 拡張と、ホストが実装する環境依存のインターフェース | ペインの型に依存しない |
| 7 | `Eventing/` | 状態変更の通知の機構 | UI のほかのフォルダに依存しない |

- `Operations/` の処理は表示文字列を保持しない。確認文や読み取れなかった理由については、操作の処理が種類と数を渡し、描画処理が文を作る
- `State/` のうち `Observation/` 以外のフォルダは、ウィンドウごとに 1 つある視点の状態を扱う。UI は選択した並びと表示設定を保存しない
- テーマトークンの CSS を置く `wwwroot/` はどの層にも属さない。ビルドは `Components/Shared/Icons/` の SVG をアイコンとして埋め込み、`IconSprite` が読み取る
- 統制テストが依存の向きを検査しないのは、`Public/` の DI 登録だけである。ここで開発者がすべての層の部品を組み合わせるためである
- 下位層で上位層の型が必要になった場合、開発者はその型（値を表す型か列挙型）を下位層へ移す。処理が必要な場合は、引数として受け取る関数やインターフェースを下位層に定義し、上位層から実装を渡す

## WindowsScreenCapture（外部観測の Windows 実装）

WindowsScreenCapture は、Windows で `Screenshot` の撮影を行うライブラリである（[recording.md](../reference/recording.md)「外部観測: Screenshot」）。このライブラリは、Observation が `Public/` に定義する撮影用のポートを実装し、ウィンドウの一覧の取得と撮影対象の特定を行う。

WindowsScreenCapture は、指定した対象の画面に変化があれば符号化済みの画像を 1 枚返し、変化がなければ null を返す。画像の符号化まで行い、符号化前のピクセルデータを Observation に渡さない。ホストがライブラリを読み込む方法、撮影方式、ウィンドウの特定規則は [host.md](../internals/host.md)「撮影（WindowsScreenCapture）」に記載する。

```
src/WindowsScreenCapture/
├── Public/                   # DI 拡張（ホスト接点）
└── （実装）                  # 窓の列挙と解決・Windows.Graphics.Capture での撮影と読み戻し・変化検知・縮小 + JPEG
```

- **対象のフレームワークは `net10.0-windows10.0.22621.0` である**。WindowsScreenCapture が `Windows.Graphics.Capture` の黄色い枠を消す API を使うためである。Windows 10 でも動作するように、実行時には OS のバージョンを確認し、利用できない API は呼び出さない
- **開発者は Windows に依存する処理（P/Invoke、WinRT、D3D11、画像の符号化）をこのモジュールに限定する**。WindowsScreenCapture には層ごとのフォルダがない
  - モジュール間の参照は `WindowsScreenCapture → Observation(Public)` の一方向だけであり、`net10.0` を対象とする Observation と UI は WindowsScreenCapture に依存しない（`Arch.WindowsScreenCapture.DependsOnObservationPublicOnly`）
  - ホストは、UI と同様に Observation に対しても、Windows に依存する機能の実装を提供する
- **WindowsScreenCapture が依存するパッケージは D3D11 バインディングの Vortice.Direct3D11 だけである**。ライセンスは MIT である。WindowsScreenCapture は画像の縮小と JPEG への符号化に WinRT（`Windows.Graphics.Imaging`）を使い、`System.Drawing` に依存しない

## ホスト（Hosts）

```
src/Hosts/
└── App/                      # デバッガの実行ファイル（exe は RealtimeDebugger）
```

- **ホストの責務は、起動処理、DI の設定、UI エンドポイント（Blazor Server）の作成、観測サーバーの起動、環境に依存するインターフェースの実装に限る**。環境に依存する処理には、ファイルの読み取りやブラウザからのログの受信などがある。開発者は「UI（デバッガ UI）」の規則をホスト全般に適用し、UI の状態、投影、観測の規則をホストには置かない
- ホストは App の 1 つだけであり、UI の有無で分けない。起動方法、エンドポイント、停止方法、配布の仕組みは [host.md](../internals/host.md)「App（デバッガ）」に記載する
- **ホストはモジュールではない**。そのため、ホストはモジュールの規約（層ごとのフォルダ、役割タグ、ConfigureAwait など）と、`src/` のモジュールを走査する統制規則の対象外である
