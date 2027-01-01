# 層の構成規則

この文書は、Domain 層と Application 層の内部での型の役割、命名、フォルダの配置、並行アクセスの規則を定める。モジュールごとのフォルダ構成と依存関係は [module-structure.md](module-structure.md) に記載する。

## ドメイン層の構成ポリシー（Domain 層を持つ全モジュール共通）

**適用範囲**: この節の規則は、Domain 層を持つ 3 つのモジュール（Instrumentation、Observation、Transformation）のドメイン層に適用する。Protocol は Domain 層を持たず、契約を定義するモジュールなので対象外である。Protocol の構成は [module-structure.md](module-structure.md)「入場基準」で定め、アーキテクチャテストで検査する。

### 役割の語彙

開発者は、ドメイン層のトップレベルの型を次のいずれかに分類する。

| 役割 | `DomainRole` | 定義 | 例 |
|---|---|---|---|
| 集約ルート | `AggregateRoot` | 集約のルートとして、ドメインの不変条件を満たすように自身の状態を管理する型 | `ProjectRuntimeState`、`ObservedProcess`、`TraceEventBuffer`（シングルトン） |
| エンティティ | `Entity` | 集約内部のドメイン概念を表し、個々のインスタンスに同一性がある型 | `ObservedProject`、`ProjectFlightRecorder`、`ExecutionNodeTable` |
| VO | `ValueObject` | 不変の値を表す型（列挙型を含む） | `TraceHitRecord`、`TraceValueKind` |
| リポジトリ | `Repository` | 集約を要素とし、メモリ上で集約の検索と記録を行う具象クラス | `ProjectRuntimeRepository`、`ProcessRepository` |
| ドメインサービス | `DomainService` | 状態を保持せずにドメインの操作を行う型 | `TraceValueInspectionService`、`IClrTypeNameResolver`（抽象） |
| 例外 | `DomainException` | ドメイン操作の失敗を表す例外型のうち、ドメイン層の契約に必要なものだけ（パーサーの抽象化で失敗の表現を統一する場合など） | `TraceValueExpressionParseException` |
| 集約内部（部品） | `AggregatePart` | ドメイン概念ではなく、コードを整理するために集約ルートのフィールドをまとめて別のクラスに分けた実装上の部品 | `ExecutionActivityBuffer`、`TracepointRegistry` |

役割ごとの実装規則を示す。

- **集約ルート**: 同じ型のインスタンスが複数ある場合、Application 層はリポジトリから集約を取得する。1 つの場合は、部品の組み立て処理がインスタンスを 1 つだけ生成し、Application 層が共有する。この集約を**シングルトン集約**と呼ぶ
- **リポジトリ**: **開発者は、要素が集約でないものをリポジトリと呼ばない**。リポジトリをインターフェースにはしない。呼び出し側が取得した集約を直接変更すると、その変更がそのまま反映されるため、開発者は Save を設けない。永続化はリポジトリの要件ではない
- **ドメインサービス**: 開発者は原則として具象クラスを使う。外部ライブラリへの依存を Infrastructure 層に限定する場合は、インターフェースを Domain 層に、実装を Infrastructure 層に置いてよい。これは依存性逆転の原則に従う構成である

次に、用語の定義と判定基準を示す。

- **ドメインオブジェクト**は、ドメイン概念そのものを表すインスタンスであり、エンティティと VO の総称である。開発者は、ユビキタス言語の名詞に対応し、ドメインを説明する文の主語や目的語になれるかどうかで判定する。リポジトリ、ドメインサービス、集約の内部部品はドメイン層に属するが、ドメインオブジェクトではない
- **エンティティと集約の内部部品の区別**: 開発者は、永続化の有無ではなく、ドメイン概念を表すかどうかで両者を区別する。子エンティティは集約の観測可能なモデルの一部として集約の外部に公開してよいが、内部部品は一切公開しない
- 開発者は分類に迷った場合、次の 2 つのテストで判断する
  - **契約テスト**: 要素の追加と取り出しが契約の一部なら、その型は要素を格納する仕組みである。この場合、インターフェースに要素型が現れ、呼び出し側は要素を単独で使う。格納する要素が契約に現れない場合は、開発者はその要素をエンティティの状態とみなす
  - **不変条件テスト**: 型がキーの一意性やスナップショットの整合性など、技術的な整合性だけを保証する場合、その型は実装上の仕組みである。ドメインの規則に従って自身の状態を管理する場合は集約である
- **判定例**: 次の 2 つはシングルトン集約である
  - `TraceEventBuffer` がシングルトン集約であるのは、容量を超えた分を破棄し、破棄した件数を正確に報告するという不変条件を持つためである
  - `ObservationConfigurationRegistry` がシングルトン集約であるのは、観測設定の台帳を原子的に置き換え、未設定と空の設定を区別するためである

### 役割タグ規約

開発者は、列挙型を含むドメイン層のすべてのトップレベルの型に、属性で役割タグを付ける（`Arch.Domain.RoleTagRequired`）。XML ドキュメントコメントの直後に `[DomainRole(DomainRole.ValueObject)]` の形式で書き、ファイルに `using RealtimeDebugger.Governance;` を追加する。列挙型の各値の名前は「役割の語彙」の表の `DomainRole` 列に示す。

- 各モジュールは、`src/Governance/` にある属性（`DomainRoleAttribute`）と列挙型を internal の型として取り込む。このため、モジュール間の依存関係は増えず、契約を定義する Protocol も統制用の属性や列挙型を公開しない
- タグは型の役割だけを表す。開発者は複数の役割を組み合わせず、抽象型などの実装形態を役割として定義しない。集約内部に置くか DI に直接登録するか、契約が入力用か出力用か、要素型は何か、抽象型かどうかは、summary の本文に 1 行で書く
- 開発者は設計判断の理由を `<remarks>` に書く

### 命名規約

- 開発者は、役割がリポジトリの型の名前に接尾辞 `Repository` を付ける
- `Registry`、`Buffer`、`Cache` は、キーで検索できる記録の仕組みなどを表す**特定の役割を示さない一般語**である。開発者は集約の内部部品にも集約ルートにもこれらの語を使ってよい

### フォルダ配置

開発者は、ドメイン層のフォルダをドメイン概念ごとに分け、次の配置規則に従う。

| 配置 | ルール | 例 |
|---|---|---|
| `Models/<Aggregate>/` | 集約ルート、リポジトリ、内部部品、その集約だけで使う VO、集約のメソッドの入出力契約を表す VO | `ProjectRuntime/`、`Processes/` |
| `Models/<概念のまとまり>/` | 集約に属さないドメイン概念を構成する VO と、その VO を状態として持つシングルトン集約を同じフォルダに置いてよい | `TraceEvents/`（`TraceEventBuffer` を含む）、Observation の `ObservationConfiguration/` と `Trace/`（`ObservationTickUpdate` と Flight Recorder が共有する Layer 2 のレコードの VO） |
| `Services/` | 状態を保持しないドメインサービスのみ（依存性逆転のためのインターフェースを含む） | `TraceValueInspectionService`、`IClrTypeNameResolver` |

開発者は、配置や依存関係について次の原則にも従う。

- 開発者は `ProjectRuntimeRepository`、`ProcessRepository` などのリポジトリを、要素となる集約と同じフォルダに置く。シングルトン集約は、その状態を構成する VO と同じ概念のフォルダに置く。例えば、`TraceEventBuffer` は `TraceEvents/` に置く
- **開発者は原則として、内部部品を所有する集約のフォルダにその部品を置く**。例は `ProjectRuntime/` の各レジストリとバッファである
  - ただし、複数の部品の型がユビキタス言語の 1 つの概念を構成する場合は、開発者はその概念のフォルダにまとめてよい。集約のフォルダには集約ルート、エンティティ、リポジトリを残し、所有関係を役割タグと summary に明記する
  - 例えば、Observation の `ExecutionActivity/` と `FlightRecorder/` の型は、`Processes/` の集約に属する `ObservedProject` の内部状態を表す
- **開発者は、データを所有するオブジェクト自体に、そのデータの排他制御を実装する**
  - 集約は自身の状態の不変条件を維持する。リポジトリは自身の対応表への登録、検索、削除の整合性だけを保証する
  - リポジトリは Save を持たず、集約への参照を直接返すため、呼び出し側は取得した集約をリポジトリの外で変更する。そのため、**リポジトリは要素となる集約の状態を保護できず、保護の責務も負わない**
  - リポジトリと集約はそれぞれ独立に排他制御を行う。例は `ProcessRepository` の対応表と `ObservedProcess` の内部状態である。両方のロックを取得しなければ維持できない不変条件がある場合、開発者は集約の境界が適切かどうかを見直す
- **集約の状態を保護する方法**: 集約は次のいずれかの方法を使う
  - `TraceEventBuffer` はロックで相互排他を実現する
  - `WatchExpressionRegistry` は、不変のスナップショットを作成して参照全体を置き換えるコピーオンライト方式を使う。実行頻度の高い処理で読み取り側がロックを取得せずに済むためである
  - `ObservedProcess` は並行コレクションに排他制御を委ねる
- **Domain 層は Application 層、Infrastructure 層、Public 層、Protocol の通信処理 `Transport` に依存しない**（`Arch.Layering.DomainNoApplication`、`Arch.Layering.DomainNoInfrastructure`、`Arch.Layering.DomainNoPublic`、`Arch.Layering.DomainNoProtocolTransport`）
- **Domain 層は `Task` や `SynchronizationContext` などの実行コンテキストの仕組みに依存しない**（`Arch.Layering.DomainNoTaskAsynchrony`、`Arch.Layering.DomainNoSynchronizationContext`）。`Interlocked` や `Volatile` などの原子操作はデータ構造に関する処理なので対象外である
  - 実行コンテキストを観測データに含める場合も、Domain 層は Infrastructure 層のハンドルを、内部構造を公開しないトークンの VO として受け渡す。例は `CaptureContextToken` である
- **シングルトン集約の分割**: 個々の要素に同一性が必要になり、要素をエンティティとして扱う場合、開発者はシングルトン集約をリポジトリと集約に分ける
  - 開発者は要素型を同じフォルダに追加し、そのフォルダを集約のフォルダとして扱う。フォルダを移動する必要はない
  - 概念の一部だけを集約にする場合、開発者はその部分を新しい集約のフォルダに分ける
- **呼び出し側は集約の内部部品を集約ルート経由でのみ操作する**。例えば、`ProjectRuntimeState` の ExecutionActivityBuffer、TracepointRegistry、WatchExpressionRegistry、LatestTraceValueSnapshotCache の各フィールドは private である。テストで認める唯一の例外は [testing.md](testing.md)「テストの方針 > 検証専用の経路」に従う
  - 開発者は部品の型を public にせず、ドメイン層の外では宣言にも処理にも使わない（`Arch.Domain.AggregatePartsConfined`）。例外を設ける場合は、該当箇所に理由を明記する
  - 開発者は、独自の不変条件を持ち、集約ルートがなくても存在できるものを、部品ではなくエンティティとする。例は Recording から復元した Flight Recorder である
- **呼び出し側は、状態を保持しないドメインサービスを集約のメソッドの引数として渡してよい**（ダブルディスパッチ）。例えば、`ProjectRuntimeState.CaptureTraceValues` は `TraceValueInspectionService` を受け取る
  - 集約ルート、エンティティ、内部部品は、ドメインサービスをフィールドに持たず、引数で受け取ったサービスも保持しない（`Arch.Domain.AggregatesHoldNoServices`）。DI の設定に依存せずに集約を構築できるようにし、サービスを設定する前に使うことを防ぐためである
- 開発者は例外の型（`[例外]`）を `Services/` ではなく、その型が属する概念のフォルダ `Models/<概念のまとまり>/` に置く
- Application 層はドメインの VO を参照、生成してよい。VO は `internal` のまま参照でき、外部に公開する必要はない。開発者が `public` にしてよい範囲は [module-structure.md](module-structure.md)「Domain と Public の分担」で定める
- 出力用の VO は集約が生成し、Application 層が使う。集約のメソッドの入力契約を表す VO は `Application/Conversion` が Protocol のメッセージから構築する
- 集約のメソッドが単に処理を委譲する場合、JIT コンパイラがメソッドをインライン化する。そのため、実行頻度の高い処理でもカプセル化と性能は両立する。開発者はインターフェース経由のメソッド呼び出し、クロージャ、中間データの生成を避ける

### 許容する非原子性の判断基準

並行アクセスがある場合に、開発者が複数のデータ構造の更新をロックで原子化しなくてもよいのは、次の条件を**すべて**満たす場合だけである。

1. **影響が一時的なものに限られる**: 起こり得る不整合は、1 回の観測の欠落や一時的な null 参照など、後続の処理で影響が解消するものに限る。データの破損、不変条件の恒久的な違反、デッドロック、リークの可能性がある場合、開発者は非原子的な更新を認めない
2. **開発者が許容範囲をコメントに明記する**: 開発者は、どの処理が非原子的か、最悪の場合にどのような影響があるか、なぜ許容するかを該当箇所に書く
3. **原子化しないことに利点がある**: 実行頻度の高い処理でのロックの回避や実装の単純化など、利点が明確である

次に、非原子的な更新を許容する場合と許容しない場合の例を示す。

- **許容する場合**: 設定サービスは判定済みの Revision をキャッシュする。プロセスの切断時に不要な項目を削除する処理と設定を適用する処理が一時的に競合すると、適用処理が接続中のプロセスにないビルドの項目を書き戻すことがある。キャッシュに 1 件が一時的に残るだけで、設定サービスが次の切断時に削除するため、開発者は両処理をロックで原子化しない
- **許容しない場合**: 瞬断後の再接続による同じ run の再登録と、古い接続の切断の検出が競合することがある。`ProcessRepository.Unregister` が無条件に run の登録を削除すると、**新しい接続の登録まで削除し、後続の処理では復旧できない**
  - そのため、`ProcessRepository.Unregister` は、切断した接続が run の現在の接続（`WebSocketClientId`）と一致するときだけ run の登録を削除する。run がすでに新しい接続に切り替わっている場合は、古い接続と run の対応だけを削除する

排他制御に使うプリミティブの選び方は [coding-standards-concurrency.md](coding-standards-concurrency.md)「並行処理・非同期」に記載する。

## アプリケーション層の構成ポリシー（Instrumentation / Observation 共通）

| 配置 | ルール | 例 |
|---|---|---|
| `Application/` 直下 | 起動、部品の接続、処理の振り分けを担う中核の型と、その入出力の型のみ | `DebuggeeRuntimeOrchestrator`、`DebuggerRuntimeOrchestrator`、`ObservationDispatchLoop`、`ProjectResolution` |
| `Application/<UseCase>/` | ユースケースごとのアプリケーションサービス。処理の構成が同じユースケースは 1 つのフォルダにまとめ、共通の処理を定義する抽象基底クラスも同じフォルダに置く | `Control/`、`ObservationTick/`、`Registration/`、`ObservationConfiguration/`、`Inspect/` |
| `Application/<共有概念>/` | 複数のユースケースが使う Application 層のポート（実装は Infrastructure 層に置く） | `CaptureContext/`（値の取得処理がアクセサーを使い、Inspect がディスパッチャーを使う） |
| `Application/Conversion/` | 層の間でモデルを変換する静的なコンバーターだけを、**利用箇所の数にかかわらずここにまとめる**（`Arch.Conversion.StaticOnly`、`Arch.Conversion.MessageConstructionConfined`） | `TraceValueNodeMessageConverter`、`VariableNodeConverter`、`InspectResponseConverter` |

- 処理の構成が同じユースケースの例は、プロジェクトごとにスナップショットを保持して設定を反映する処理である
- 開発者は、1 つのユースケースだけが使うポートをそのユースケースのフォルダに置く。`CaptureContext/` では、トークンを発行する側と解釈する側の実装が対になることを、両方のポートを同じフォルダに置いて示す
- `Application/Conversion/` のコンバーターは、Protocol のメッセージと、Domain 層の VO または Public 層のモデルとの相互変換や、列挙型の値の対応付けを行う

開発者は、依存関係と処理の分担について次の原則にも従う。

- **Application 層は Composition と Protocol の通信処理 `Transport` に依存しない**（`Arch.Layering.ApplicationNoComposition`、`Arch.Layering.ApplicationNoProtocolTransport`）
  - Infrastructure 層の `Messaging` は Application 層に依存しない（`Arch.Layering.InfrastructureMessagingNoApplication`）
  - 設定、session、Recording のユースケースは Application 層のポートに依存し、Infrastructure 層のアダプタを直接使わない（`Arch.Layering.ObservationConfigurationUseCaseNoInfrastructure`、`Arch.Layering.SessionUseCaseNoInfrastructure`、`Arch.Layering.RecordingUseCaseNoInfrastructure`）
- **Conversion はユースケースの判断を行わない**。アプリケーションサービスは、レジストリの検索や集約のメソッドの呼び出しなど、判断や状態の参照を伴う処理を担当し、純粋な変換にだけ Conversion を使う（`Arch.Conversion.NoDecisionMarkers`）
  - **許可する分岐**: Conversion は、列挙型の値の対応付け、任意のフィールドの有無や値が null かどうかの判定、空のコレクションの処理の高速化、`ArgumentNullException` による引数の検証のために処理を分けてよい。いずれの分岐も、ユースケースが入力を受理するかどうかには影響しない
  - **禁止する処理**: Conversion は、入力値の妥当性に基づく受理や拒否、`ArgumentNullException` 以外の例外を使った業務規則の検証、リポジトリ、レジストリ、アプリケーションサービスの参照、集約の操作を行わない
  - Conversion を使う Application 層のユースケースが入力値の妥当性を検証し、集約と VO がドメインの不変条件を維持する
- **開発者は、Application 層が決める応答ステータスを Domain 層の列挙型には定義せず、Protocol のステータスを直接使う**。Domain 層の列挙型は、Domain 層での評価結果だけを表す
  - アプリケーションサービスは、どのステータスを返すかを決める。`Application/Conversion` の失敗応答用のファクトリが、メッセージの文面を含む応答を組み立てる
- **開発者は出力の型に応じてコンバーターの名前を決める**。出力が Protocol のメッセージなら `Xxx**Message**Converter`、Domain 層の VO または Public 層のモデルなら `XxxConverter` とする。入力が Protocol のメッセージでも、出力が Domain 層か Public 層の型なら `MessageConverter` は使わない
- オーケストレーターは部品の接続と処理の振り分けを一元管理する。各処理を担当するサービスは、オーケストレーターを経由せずに Router または Channel を直接使ってメッセージを送信する
- **Public 層のエントリポイントである `DebuggerHost` と `InstrumentationFacade` は、オーケストレーターだけに依存する**。オーケストレーターは、公開 API のすべてのコマンドとクエリ、受信メッセージをそれぞれの処理に対応付ける定義を 1 か所にまとめる。Public 層が個々のアプリケーションサービスに直接依存しないようにするためである
  - `DebuggerHost` は例外として `BuildSnapshotStore` を保持し、ビルドスナップショットの保存先を返すためにだけ使う
  - `InstrumentationFacade` は例外として、実行頻度の高い処理で `ExecutionNodeContext` を直接呼び出す
