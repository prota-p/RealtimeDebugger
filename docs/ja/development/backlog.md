# バックログの読み方

[backlog.tsv](backlog.tsv) は、まだ着手していない項目を 1 項目につき 1 行で記載するタブ区切りの表である。この文書は、表の各列の意味と領域の選び方を説明する。

開発者は、追加したい機能、操作性の改善、制約の解消、設計の見直し、調査、開発ツールとテストの改善を表に記載する。統制テストは表の形式と語彙を検査する（`Arch.Docs.BacklogWellFormed`）。

この表は既知の制約の一覧ではない。開発者は制約を [environments.md](../guide/environments.md) と reference の各文書に記載する。解消する予定の制約に限り、各文書から `[B026](backlog.tsv)` の形式で表の該当する行を参照する。

## 表の列

| 列 | 内容 |
|---|---|
| `id` | `B001` の形式の識別子。開発者は割り当てた番号を変更せず、削除した行の番号も再利用しない |
| `領域` | 項目の内容を決めるときに更新する文書に基づく分類（「領域と更新する文書」） |
| `種別` | 変更の種類。製品の領域では `機能`、`操作性`、`制約の解消`、`設計の見直し`、`調査` のいずれか、開発プロセスでは `道具`、`手順`、`文書` のいずれか |
| `題` | 1 行で表した項目名 |
| `概要` | 1〜2 文の説明。見送りの場合は、開発者が見送る理由と再評価の条件を記載する |
| `状態` | `未着手`、`起票済み`（作業を開始した状態）、`見送り` のいずれか |

開発者は、完了した項目の行を削除する。経緯は Git の履歴で確認できるため、完了した項目の一覧は作らない。

## 領域と更新する文書

開発者は、項目の内容を決めるときに更新する文書に基づいて、領域を 1 つ選ぶ。画面の規則を変えずに外観を改善する場合は、デバッガ UI を選ぶ。記録や表示の対象を変える場合は、その機能の領域を選ぶ。

| 領域 | 更新する文書 |
|---|---|
| 計装の範囲 | [observation.md](../reference/observation.md)「計装の対象と制約」 |
| 実行活性（Layer 1） | [observation.md](../reference/observation.md)「Layer 1: Execution Activity（実行活性）」 |
| トレース（Layer 2） | [observation.md](../reference/observation.md)「Layer 2: Trace（詳細観測）」 |
| WaitPoint | [execution-control.md](../reference/execution-control.md)「実行制御」 |
| フライトレコーダー | [recording.md](../reference/recording.md)「フライトレコーダー」（Screenshot を含む） |
| AI 連携 | [ai-integration.md](../reference/ai-integration.md)「AIエージェント連携」 |
| 横断基盤 | [architecture.md](../internals/architecture.md) と、関連する機能の reference。対象は、複数の領域に共通する仕組み（時間軸、文の番号、制御チャネル、観測設定の SoT、記録の保持範囲、ビルドスナップショット）と管理機能である |
| 対応環境 | [environments.md](../guide/environments.md)「対応環境と既知の制約」と、[architecture.md](../internals/architecture.md)「対象環境による違い」 |
| セキュリティ | [threat-model.md](../security/threat-model.md) |
| デバッガ UI | [ui/overview.md](../reference/ui/overview.md)、[ui/problems.md](../reference/ui/problems.md) |
| 開発プロセス | ツールとテストプロジェクトの README、[testing.md](testing.md)、[coding-standards.md](coding-standards.md) |
