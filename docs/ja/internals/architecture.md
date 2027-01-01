# アーキテクチャ

この文書は、RealtimeDebugger のコードを初めて読む開発者向けに、RealtimeDebugger の全体構成を説明する。各構成要素がどのプロセスで動作し、リポジトリのどのフォルダに対応するかを示す。各モジュールの内部設計と実装上の規約については、末尾の「関連文書」に参照先を示す。用語は[用語集](../concepts/ubiquitous-language.md)に従う。

## 全体構成

RealtimeDebugger は、次の 3 段階で動作する。

1. ビルド時に、Transformation が利用者のアプリのアセンブリへ観測用のコード（probe）を挿入する
2. 実行時に、Instrumentation がデバッグ対象のプロセス内から実行の事実を送信する
3. 別のプロセスで動作するデバッガが実行の事実を受信し、保持して表示する

```mermaid
flowchart LR
  subgraph BUILD["ビルド時"]
    DLL["コンパイル済みの<br/>DLL + PDB"]
    T["① Transformation<br/>probe の挿入<br/>Map とソースの埋め込み"]
    DLL --> T
  end
  subgraph G["デバッグ対象のプロセス（利用者のアプリ）"]
    APP["利用者のコード<br/>（probe 挿入済み）"]
    I["② Instrumentation<br/>実行の記録と送信<br/>観測設定の適用"]
    APP -->|"probe が呼び出す"| I
  end
  subgraph D["デバッガのプロセス（⑦ Hosts/App）"]
    O["④ Observation<br/>受信、保持、記録<br/>観測設定の管理"]
    UI["⑤ UI<br/>画面表示<br/>操作の受け付け"]
    CAP["⑥ WindowsScreenCapture<br/>デバッグ対象の画面の撮影"]
    O <--> UI
    CAP --> O
  end
  BR["利用者（ブラウザ）"]
  AI["AI エージェント"]
  F[".rtd/ のファイル<br/>session、観測設定、Recording"]
  T -->|"計装済みの DLL"| APP
  I <-->|"③ Protocol（WebSocket）"| O
  UI <-->|"画面"| BR
  O <-->|"Control API（HTTP）"| AI
  O <-->|"読み書き"| F
  AI -.->|"読み取り"| F
  classDef module stroke-width:3px
  class T,I,O,UI,CAP module
```

図では、構成要素を左から右へ処理の順に並べている。枠は実行の場所を表し、ビルド時、デバッグ対象のプロセス、デバッガのプロセスの 3 つがある。番号（①〜⑦）を付けた要素が RealtimeDebugger のモジュールで、番号は「モジュール一覧」の表と対応する。番号のない要素は、RealtimeDebugger の外部にあるもの（利用者のコード、利用者、AI エージェント、ファイル）である。

### 実行の場所ごとの役割

| 実行の場所 | 役割 |
|---|---|
| ビルド時 | ① Transformation は、利用者のソースコードを変更せず、コンパイル済みのアセンブリの文ごとに probe を挿入する |
| デバッグ対象のプロセス | probe が呼び出す ② Instrumentation は、実行された文を常時記録し、Tracepoint のある文では値も記録して、tick（送信周期）ごとにデバッガへ送信する |
| デバッガのプロセス | ⑦ Hosts/App は、④ Observation、⑤ UI、⑥ WindowsScreenCapture を 1 つの実行ファイルに組み込む |

- ① Transformation は、probe の番号と文の対応表（Instrumentation Map）を同じ DLL に埋め込む。ビルド時点のソースのコピー（ビルドスナップショット）も埋め込む
- ② Instrumentation は、デバッガから受信した観測設定を、実行を止めずに適用する。観測設定は、どの文に Tracepoint、WaitPoint、Watch Expression を置くかを指定する
- ④ Observation は、受信したデータの保持と記録（Flight Recorder）、観測設定の正本の管理を行う
- ⑤ UI は、Observation のデータを画面に表示し、利用者の操作を要求として Observation へ渡す
- ⑥ WindowsScreenCapture は、デバッグ対象の画面を撮影する

### プロセス間と外部とのインターフェース

| インターフェース | 内容 |
|---|---|
| ③ Protocol（WebSocket） | デバッグ対象とデバッガの両方のプロセスに含まれる Protocol が、プロセス間で送受信するメッセージの形式を定義する |
| 画面 | 利用者は、Blazor Server で実装した UI をブラウザで閲覧する |
| Control API（HTTP） | AI エージェントとスクリプトが、観測設定の変更と観測データの取得に使用する |
| `.rtd/` のファイル | AI エージェントは、Observation が書き出す実行中の記録（session）、観測設定、保存した記録（Recording）も直接読み取る |

- デバッグ対象は、登録と観測データをデバッガへ送信する。デバッガは、観測設定、WaitPoint の解除、式の評価の要求をデバッグ対象へ送信する
- Control API は画面と同じ Observation に接続するため、利用者と AI エージェントは同じデータを参照する

### 対象環境による違い

対象環境が異なっても、構成は同じである。異なるのは、ビルド時に Transformation を起動する経路だけである。

| 対象環境 | Transformation の起動 | デバッグ対象のプロセス |
|---|---|---|
| .NET | MSBuild のターゲットが起動する | .NET のプロセス |
| Unity | Unity のコンパイル後に、⑧ UnityCodeGen が起動する | Unity の Editor（Play Mode）、または Player |
| Blazor WebAssembly | MSBuild のターゲットが起動する | ブラウザ内の WebAssembly |

どの環境でも、デバッグ対象に組み込んだ ② Instrumentation が、同じ Protocol でデバッガと通信する。

## モジュール一覧

モジュールは `src/` の下のフォルダに対応し、フォルダ名がモジュール名である。対応は次の表に示す。プロジェクトと名前空間の命名規則は [module-structure.md](../development/module-structure.md)「リポジトリの最上位と名前」に記載する。

| # | モジュール | 実行の場所 | 責務 | ターゲット | 配布形態 |
|---|---|---|---|---|---|
| ① | `Transformation` | ビルド時（CLI として起動） | DLL と PDB に基づく計装の計画、probe の挿入、Instrumentation Map とビルドスナップショットの生成 | .NET 10 | 計装パッケージに同梱（`tools/`） |
| ② | `Instrumentation` | デバッグ対象のプロセス | 実行の記録と送信、観測設定の適用、WaitPoint による待機、式の評価 | .NET Standard 2.0 | NuGet パッケージ `RealtimeDebugger.Instrumentation` |
| ③ | `Protocol` | デバッグ対象とデバッガの両方 | メッセージの定義、Instrumentation Map の形式、WebSocket による転送 | .NET Standard 2.0 | 計装パッケージとデバッガに同梱 |
| ④ | `Observation` | デバッガのプロセス | 受信、保持、Flight Recorder、Recording、観測設定の管理、Control API | .NET 10 | デバッガに同梱 |
| ⑤ | `UI` | デバッガのプロセス | 画面（Blazor コンポーネント）での観測データの表示と操作の受け付け | .NET 10 | デバッガに同梱 |
| ⑥ | `WindowsScreenCapture` | デバッガのプロセス（Windows のみ） | Screenshot の撮影 | .NET 10（Windows） | デバッガに同梱（起動時に読み込む） |
| ⑦ | `Hosts/App` | デバッガの実行ファイル | モジュールの組み立てと起動のみ（独自の機能は持たない） | .NET 10 | dotnet tool `RealtimeDebugger` |
| ⑧ | `UnityCodeGen`、`UnityPackage` | Unity の Editor | Unity のビルドから Transformation を起動する処理と、Unity 用パッケージの定義 | Unity | Unity パッケージ（UPM） |

`src/Governance` は、アーキテクチャテストが参照する属性のソースを含むフォルダであり、モジュールではない。属性の規約は [layer-policies.md](../development/layer-policies.md)「役割タグ規約」に記載する。

### 依存関係

```mermaid
flowchart TB
  App["⑦ Hosts/App"] --> UI["⑤ UI"]
  App --> Obs["④ Observation"]
  App -.->|"起動時に読み込む"| Cap["⑥ WindowsScreenCapture"]
  UI --> Obs
  Cap --> Obs
  Obs --> P["③ Protocol"]
  Ins["② Instrumentation"] --> P
  Tr["① Transformation"] --> P
  U["⑧ UnityCodeGen"] -.->|"子プロセスとして起動する"| Tr
```

- 矢印は参照の方向を表す。Protocol は他のモジュールに依存しない
- デバッグ対象の Instrumentation は、デバッガの Observation や UI を参照しない。逆に、Observation と UI も Instrumentation を参照しない。デバッグ対象とデバッガが共有するのは Protocol だけである
- Instrumentation は利用者のアプリのプロセス内で動作するため、外部パッケージへの依存を最小限にしている
- アーキテクチャテスト（`tests/Architecture`）は、依存関係の規則を検証する

## 処理の流れ

この節では、代表的な 2 つの処理について、モジュール間の処理の流れを示す。

### 観測データの流れ

次の表は、デバッグ対象が文を実行してから、デバッガがその結果を画面に反映するまでの流れを示す。

| # | 処理する要素 | 処理 |
|---|---|---|
| 1 | 利用者のコード | 文の実行直前に、probe が Instrumentation を呼び出す |
| 2 | Instrumentation | 文の実行を記録し、Tracepoint がある場合は値も記録する |
| 3 | Instrumentation → Observation | tick ごとに、記録を 1 つのメッセージ（`ObservationTickMessage`）にまとめて送信する |
| 4 | Observation | 文ごとの最新の状態を更新し、tick ごとの履歴を Flight Recorder に追加して、`.rtd/session/` にも書き出す |
| 5 | UI | 更新された状態を受け取り、画面（Heatmap の色、Trace Log の行）に反映する |

### 観測設定の反映

次の表は、利用者が画面で Tracepoint を設定してから、デバッグ対象が設定を適用するまでの流れを示す。

| # | 処理する要素 | 処理 |
|---|---|---|
| 1 | UI | 利用者の操作を受け付け、Tracepoint の追加を Observation へ要求する |
| 2 | Observation | 観測設定の正本を更新し、`.rtd/config/observation/` に保存する |
| 3 | Observation → Instrumentation | 接続中のデバッグ対象へ観測設定を送信する |
| 4 | Instrumentation | 実行を止めずに観測設定を適用し、適用結果をデバッガへ返す |

AI エージェントが Control API で設定する場合は、手順 2 以降が同じである。

## リポジトリ構成

```
src/      製品のコード（module とホスト）
tests/    テストプロジェクト（テスト層ごと）、テスト用のライブラリ、テスト用の debuggee
dev/      開発用ツール（tools/）、サンプルの debuggee（samples/）、Unity 用のプロジェクト（unity/）
docs/     ドキュメント（日本語版が原本）
```

依存関係は dev から tests、tests から src への一方向で、製品のコードは tests と dev を参照しない。例外は [module-structure.md](../development/module-structure.md)「リポジトリの最上位と名前」に記載する。開発者は、`dotnet dev.cs` でビルド、テスト、デバッガの起動を行う。

## モジュールの内部構成

Instrumentation、Observation、Transformation の 3 つは、内部を同じレイヤー構成のフォルダに分けている。ドメイン駆動設計のレイヤー構成に基づき、データとその規則を Domain に置き、通信、ファイル、ログなどの外部との入出力を Infrastructure に分離する。

| フォルダ | 配置するもの |
|---|---|
| `Public/` | モジュールの外部に公開する API（呼び出し先のクラスと、公開する型） |
| `Application/` | 受信したデータを Domain に渡し、結果を送信するユースケースの処理 |
| `Domain/` | 観測データと観測設定を表す型と、その規則（他のレイヤー、通信、非同期処理の仕組みに依存しない） |
| `Infrastructure/` | 外部との入出力（WebSocket、ファイル、ログ） |
| `Composition/`、`Config/` | オブジェクトの組み立てと、定数、オプション |

- Domain のフォルダは、技術的な種類ではなく、概念のまとまり（集約）ごとに分かれている。たとえば Observation の `Domain/Models/Processes/` には、接続中のデバッグ対象とそのプロジェクトの状態を表す型がある
- Protocol、UI、WindowsScreenCapture、Hosts/App は、レイヤー構成のフォルダを持たない。Protocol は契約の種類ごと、UI は画面の構成要素ごとにフォルダを分ける

## 関連文書

| 内容 | 文書 |
|---|---|
| モジュールごとのフォルダの分け方と依存の規則 | [module-structure.md](../development/module-structure.md) |
| Domain 層と Application 層の構成規則（型の役割、命名、配置、並行アクセス） | [layer-policies.md](../development/layer-policies.md) |
| 観測データの保持 | [observation-store.md](observation-store.md) |
| コード変換の方式（文の選択、probe の挿入） | [code-transformation.md](code-transformation.md) |
| メッセージと Instrumentation Map の契約 | [protocol.md](protocol.md) |
| Inspect と WaitPoint の設計 | [inspect-and-waitpoint.md](inspect-and-waitpoint.md) |
| 観測設定の永続化 | [configuration-persistence.md](configuration-persistence.md) |
| UI の内部設計 | [ui-internals.md](ui-internals.md) |
| デバッガの起動、公開するポート、配布、画面の撮影 | [host.md](host.md) |
| 対象環境ごとの条件と制約 | [environments.md](../guide/environments.md) |
| 概念モデル | [conceptual-model.md](../concepts/conceptual-model.md) |
| コーディング規約、テストの構成 | [coding-standards.md](../development/coding-standards.md)、[testing.md](../development/testing.md) |
