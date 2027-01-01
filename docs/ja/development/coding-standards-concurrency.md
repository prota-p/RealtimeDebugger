# 並行処理・非同期

この文書は、[coding-standards.md](coding-standards.md)「並行処理と非同期処理」の詳細であり、並行処理と非同期処理の実装規約だけを定める。Domain 層の排他制御の方法、バックプレッシャーに関する設計判断の記録、更新を原子的に行わなくてもよい条件は [layer-policies.md](layer-policies.md) に記載する。競合を確実に再現するテストやテスト用の TimeProvider を使った検証方法は [testing.md](testing.md) に記載する。
この文書では各規約に準拠した実装例を 1 つずつ示す。開発者は、例と異なる書き方を選ぶ場合、該当箇所に理由をコメントで書く。アナライザーは `.razor` の `@code` 内も同じ規約で検査する。

## 排他プリミティブの選択基準

| 目的 | プリミティブ | 実装例 |
|---|---|---|
| await を含む区間の処理を直列化する | `SemaphoreSlim(1,1)` を使い、`finally` で `Release` を呼び出す | `ObservationConfigurationService._observationConfigurationGate` |
| await を含まない短い同期処理で相互排他を行う | `lock` | `ObservationConfigurationPersistence._lifecycleGate` |
| 複数の書き込み元からのデータを 1 つの処理で読み取る | `Channel`（`SingleReader = true`） | `ObservationTickPipeline` |
| Domain 層の集約が自身の状態への並行アクセスを制御する | layer-policies.md「ドメイン層の構成ポリシー」に定める 3 つの方法。ロック、コピーオンライト、並行コレクションへの委譲 | `TraceEventBuffer`、`WatchExpressionRegistry`、`ObservedProcess` |

- 開発者は、表の方法で実装できない場合だけ、低レベルのプリミティブ（`Interlocked`、`Volatile`）を使い、理由をコメントで書く。文を実行するたびに呼び出す処理については、既存の設計判断を維持する
- 開発者は、複数のデータ構造の更新を意図的に 1 つの原子操作にまとめない場合、layer-policies.md「許容する非原子性の判断基準」に従う

## lock の型と命名

- **型**: 開発者は、ロック用のフィールドに、net10.0 のプロジェクトでは `System.Threading.Lock` を、netstandard2.0 のプロジェクトである Protocol と Instrumentation では `object` を使う（`Arch.Concurrency.NoObjectLock`）。`Lock` は .NET 9 以降でしか使えないためである。開発者は `object` を使う理由をコメントで書く
- **名前と保護範囲**: 開発者はフィールド名を `_xxxGate` の形式で付け、**ロックで保護する状態と保護しない状態をフィールドのコメントに明記する**。実装例は `ObservationConfigurationPersistence._lifecycleGate` である
- **ロックの保持期間**: 開発者は `lock` ブロック内で await を使わない。コンパイラは `SemaphoreSlim` ではこの制約を検査しないため、開発者はセマフォの保持期間を最小限にし、必ず `finally` で解放する

## CancellationToken の受け渡し

- **引数の受け渡し**: 各メソッドは、受け取った CancellationToken（ct）を末端の待機処理や入出力処理まで渡す。開発者は、意図的に渡さない場合、必ず理由をコメントで書く。実装例は `DebuggerRuntimeOrchestrator.OnClientConnected` のハンドラー登録である。開発者は、プロセスの登録処理に ct を渡さない理由を、コメントに記載している。登録処理が待つのは run の台帳への短い 1 回の書き込みだけであり、その書き込みを途中で中断しないためである
- **起動と停止**: 開発者は `StartAsync(ct)` と `StopAsync(ct)` を対で定義し、それぞれの ct の用途を区別する
  - `StartAsync` は、接続の確立などの**起動処理を中止するため**に ct を使う。起動済みの処理は `StopAsync` が停止する。実装例は `WebSocketMessageBroker.StartAsync` である
  - `StopAsync` は、**正常終了を待つのをやめて強制破棄に移るため**に ct を使う。停止処理自体は必ず完了し、呼び出し元に `OperationCanceledException` をスローしない。ct の意味は `IHostedService.StopAsync` と同じである
- **キャンセルと失敗の区別**: 開発者は、キャンセルを失敗として扱わず、`catch (OperationCanceledException) when (ct.IsCancellationRequested)` で区別して呼び出し元に伝える。Warning や Error のログには出力しない。実装例は `ObservationConfigurationService.ApplyToProcessAsync` である。停止に伴うキャンセルを内部で処理する `ObservationTickPipeline.StopAsync` などでは、ログ出力は Debug にとどめる
- **非同期ハンドラー**: ブローカーの非同期ハンドラーは、ブローカーの有効期間に対応する ct を受け取る。キューへの追加やロックの取得など、ハンドラー内で待機する処理まで ct を渡す。`WebSocketMessageBroker.RegisterAsyncHandler` の XML ドキュメントにこの契約を記載する

## 停止と破棄の手順

開発者は、停止と破棄の処理を次の順序で実装する。該当しない段階は省略してよいが、順序は入れ替えない。実装例は `WebSocketMessageBroker.DisposeAsync` と `ObservationConfigurationPersistence.StopAsync` である。

1. **重複実行の防止**: 開発者は、停止処理を何度呼び出しても 1 回だけ実行するように、`Interlocked.Exchange` でフラグを更新する。後から呼び出した側も受理済みの処理の完了を確認する必要がある場合だけ、破棄処理用のセマフォ（`SemaphoreSlim(1,1)`）とフラグを併用する
2. **受け付けの終了**: 停止処理は、受け付けの可否を示すフラグか `Writer.TryComplete` を使って、新しい処理の受け付けを終了する
3. **停止の通知**: 停止処理は、停止用の CancellationTokenSource（CTS）を使って、待機中の処理にキャンセルを通知する
4. **処理の停止**: 停止処理は、タイマー、監視処理、ループを停止する。ループの終了待ちは、正常終了を待つ時間の上限に達した場合と、`StopAsync(ct)` の ct でキャンセルを要求した場合のどちらでも中止できるようにする
5. **受理済みの処理の完了待ち**: 停止処理は、追跡中のタスクの集合に対して `WhenAll` を呼び出すか、ロックを取得できるかどうかを確認して、受理済みの処理が終了するまで待つ

- **タイマーの解放**: 開発者は、正常終了を待つとき、net10.0 では `Task.WaitAsync` を使う。netstandard2.0 には `WaitAsync` がないため、キャンセルできる形で `WhenAny` を使う。`Task.WhenAny + Task.Delay` を使う場合、対象の処理が先に完了したら、停止処理は**必ず Delay の CTS をキャンセルしてタイマーを解放する**
- **停止の完了**: `StopAsync` と `DisposeAsync` は何度呼び出しても安全に動作し、必ず処理を完了する。ct の意味は「CancellationToken の受け渡し」に従う

## fire-and-forget の書き方

開発者が `_ = SomethingAsync(...)` と書けるのは、非同期処理を次のいずれかの方法で管理する場合だけである。

1. **タスクを追跡する場合**: 呼び出し側は生成したタスクを追跡対象の集合に登録するか、順に実行するタスクの列に追加する。`DisposeAsync` または `StopAsync` がタスクの完了を待つ。例えば、タイマーのコールバックが `ObservationConfigurationPersistence._writeChain` に追加した書き込み処理の完了を、`StopAsync` が await で待つ
2. **タスクを追跡しない場合**: タスク内の処理がすべての例外を捕捉し、ログに記録する。開発者はタスクを追跡しない理由をコメントに明記する

開発者は、どちらの方法も使わずに `_ =` と書いてはならない。停止時に処理が未完了のまま残り、呼び出し側が例外を検出できなくなるためである。

開発者は `async void` を使わない。呼び出し側が例外を検出できないままプロセスが異常終了するためである。戻り値を返せないイベントハンドラーでも、開発者は上記のように例外を捕捉して記録する形式を使う（`Arch.Concurrency.NoAsyncVoid`）。

## イベントの発行

- **原則**: イベントの発行元は、購読者の例外が内部状態や受信ループに影響しないように、共通のヘルパーメソッド `SafeEventRaiser.Raise` を使う。このメソッドは購読者の例外を Warning としてログに記録し、処理を続ける。実装例は `DebuggerRuntimeOrchestrator` のイベント発行処理である
- **例外**: 開発者は、購読者の例外を呼び出し元に伝える必要がある場合だけ、理由をコメントに書いて `?.Invoke` を直接使ってよい。例えば、`WebSocketMessageRouter.AcceptAsync` は、`OnClientConnected` でのハンドラー登録の失敗を、セッション確立の失敗として呼び出し元に伝える

## タイムアウトと容量の定数

- 開発者は、タイムアウト、容量、再試行回数の値を処理の中に直接書かず、オプションかモジュールごとの定数クラスにまとめ、値の根拠を記録する。実装例は `DebuggerHostOptions.ObservationConfigurationWriteDebounce` である
- 開発者は、有界キューなどバックプレッシャーを制御するバッファの容量と、上限に達した場合の動作を、設計判断として layer-policies.md に記録する。例えば、`TraceEventBuffer` は上限を超えたデータを破棄し、破棄した件数を数える

## 時刻と時間の取得

- **周期、遅延、タイムスタンプ**: 開発者は `TimeProvider` を注入して使う（`Arch.Concurrency.NoWallClock`）。`DateTimeOffset.UtcNow` や `DateTime.Now` を直接参照せず、`Stopwatch` と `Task.Delay` を直接組み合わせて周期を制御しない。例えば、`ObservationConfigurationPersistence` は注入した `TimeProvider` でデバウンス用のタイマーを作成し、失敗時刻を取得する。そのため、開発者はテスト用の時計で同じ条件を再現できる
- **タイムアウトと待ち時間**: 開発者は、テストで変更する値をオプションとして外部から渡す。例えば、`InspectEvaluationOptions.EvaluationStartTimeoutMs` で指定した時間が経過したかどうかは、注入した `TimeProvider` の `Delay` で判定する
- **例外**: 開発者は、起動時に 1 回だけ出力するログの時刻や、実行頻度の高い処理で仮想メソッドの呼び出しコストが計測上問題になる箇所を例外とする場合、理由をコメントで書く
- **適用範囲外**: OS がスレッドを待機させる `ManualResetEventSlim.Wait(timeout)` は時計を読み取らないため、対象外である。例えば、`WaitPointGateController` の時間制限付きの待機が該当する。テスト用の時計を使うには、スレッドプールのタイマーで待機を解除する実装が必要になる。その場合、スレッドプールに空きがないと待機の解除が遅れる

## ConfigureAwait の方針

- **原則**: 開発者は src のモジュールをライブラリとして扱い、**すべての await に `.ConfigureAwait(false)` を付ける**。実装例は `WebSocketMessageBroker` である
  - Instrumentation は任意のデバッグ対象の中で動作し、デバッグ対象が UI 用の SynchronizationContext を持つ場合がある。Observation もデバッガの UI ホスト内で動作する。呼び出し側の同期待機によるデッドロックや、UI スレッドへの継続処理の集中を防ぐには、開発者が処理経路上のすべての await にこの規則を適用する必要がある
- **適用範囲**: この規則は src のモジュールだけに適用し、**`src/UI` の Blazor コンポーネントと `src/Hosts/` のホストは対象外**とする。ホストの UI イベントハンドラーなど、await の後に UI 部品を操作する処理も対象外である。Blazor のレンダラーが正しく再描画できるように、これらの処理では同期コンテキストを保持する必要がある。テストコードにもこの規則は適用しない
- **特定のスレッドでの実行**: 開発者は、await による暗黙の同期コンテキストの取得に依存せず、実行先を明示的に指定する。例えば、`SynchronizationContextCaptureContextDispatcher` は `Post` で Capture Context に Inspect の評価を要求する。渡すデリゲートは await を含まない同期 `Action` に限る。完了通知の継続処理を同じコンテキスト上で続けて実行しないように、`RunContinuationsAsynchronously` を使う
- **同期待機の禁止**: 開発者は、ライブラリ内で `.Result`、`.Wait()`、`.GetAwaiter().GetResult()` による同期待機を行わない。`ConfigureAwait(false)` は呼び出し側の同期待機に備えるための対策であり、ライブラリ内で同期待機を許可する理由にはならない

## バックプレッシャーの方針の記録

開発者は、データを生成する処理と受け取る処理の間にバッファを追加するときや、バッファを変更するときに、次の 3 つの方針から 1 つを選ぶ。選択した理由の要点は該当箇所のコメントに、設計判断は layer-policies.md に記録する。

| 方針 | 選ぶ場面 | 実装例 |
|---|---|---|
| 容量に上限を設け、`FullMode.Wait` を使う | データの欠損を許容できず、生成側を待機させてバックプレッシャーをかける必要がある場合 | `WebSocketMessageBroker` の送信キュー（容量 256） |
| 上限を超えたデータを破棄し、件数を数える | 観測データなど、欠損を正確に報告すれば欠損を許容できる場合 | `TraceEventBuffer`（設計判断は layer-policies.md に記載） |
| 容量に上限を設けない | 生成側の処理でデータ量に上限があり、バッファにも上限を設ける利点が実装の複雑さに見合わない場合 | 開発者はこの方針を選ぶときに理由を記録する |
