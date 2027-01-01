# 導入と設定

RealtimeDebugger の入れ方と、設定の一覧です。最短の手順は [README](../../../README.ja.md) の「使い方」に、機能の試し方は [はじめての RealtimeDebugger](getting-started.md) にあります。

RealtimeDebugger は 2 つの部品でできています。

| 部品 | 入れる場所 | 役割 |
|---|---|---|
| デバッガ本体（コマンド `rtd`） | 開発する PC | 画面を出し、記録を保存します |
| 計装のパッケージ | RealtimeDebugger で調べるプログラム（以降、デバッグ対象と呼びます）のプロジェクト | ビルドのときに、コンパイル済みの DLL へ観測用のコードを差し込みます（以降、計装と呼びます）。ソースファイルは書き換えません |

## 導入に必要なもの

- ビルドする PC と、デバッガ本体を動かす PC に、.NET 10 以降の SDK
- 画面を開くブラウザ（Chrome か Edge）
- Unity で使うときは、Unity 6 以降

デバッグ対象の環境ごとの条件は、[対応環境と制約](environments.md) にあります。

## デバッガ本体を入れて起動する

```
dotnet tool install -g RealtimeDebugger --prerelease
rtd
```

デバッグ対象のリポジトリの中でデバッガを起動します。ブラウザで画面（`http://localhost:5710/`）が開きます。

- **`.rtd/` フォルダ**: 観測設定と記録の保存先です。デバッガは現在のフォルダから上位のフォルダに向かって `.rtd/` を探し、見つからなければ git のリポジトリのルートに作ります。git のリポジトリでなければ、現在のフォルダにソリューションがあるときに限り、そこに作ります。別の場所を使うときは `--root <フォルダ>` を付けます
- **デバッガが起動時に書くファイル**: 計装の有効・無効を決める `.rtd/instrument.props` と、AI エージェント向けの skill のファイル `.rtd/SKILL.md`（下の「AI エージェントに使わせる」）です
- **止め方**: ブラウザのタブを閉じても、デバッガ本体は止まりません。起動した端末で Ctrl+C を押すか、画面のツールバーのメニューから止めます
- **ポート**: 画面は 5710、デバッグ対象からの接続は 5700 です。変え方などのオプションは `rtd --help` で出ます
- **ログ**: デバッガ本体のログの場所は、起動のときに端末へ出ます

## .NET のアプリを計装する

調べたいプロジェクトに、パッケージを追加します。計装されるのは、パッケージを直接追加したプロジェクトだけです。

```
dotnet add package RealtimeDebugger.Instrumentation --prerelease
```

あとは、Debug の構成のまま、いつもどおりビルドして実行します（`dotnet run`、または Visual Studio の F5）。ビルドは、プロジェクトを計装したときに `is instrumented` の 1 行を出力します。計装しなかったときは `is not instrumented` と、その理由を出力します。

- 計装されたビルドの出力は `bin/Rtd/Debug/` に分かれます。ふだんの `bin/Debug/` には、計装された DLL は入りません
- 構成は Debug のままなので、`#if DEBUG` などの条件はふだんどおりに働きます
- デバッグ対象は `ws://localhost:5700/ws` に接続します。別の接続先を使うときは、環境変数 `RTD_OBSERVATION_URL` を設定します
- バージョンを `0.1.0-*` のように範囲で書いたときは、新しい版が出ても、復元済みのプロジェクトは前の版のままです。`dotnet restore --force-evaluate` で新しい版に替わります
- デバッガは、プロジェクトを `.rtd/` のあるフォルダからの相対パスで識別します。上位のフォルダに `.rtd/` がないままビルドすると、ビルドは警告を出し、そのプロジェクトは観測設定から指定できません。先にデバッガ本体を起動して `.rtd/` を作ります
- 計装していないプロジェクト（テストプロジェクトやツール）が計装したプロジェクトを参照するとき、参照する側は計装前の DLL を受け取ります。参照する側に設定は要りません
- 計装を行うツールは、パッケージに 2 つの版が入っています。Native AOT 版は、あらかじめ機械語にコンパイルした実行ファイルで、Windows x64 と Linux x64 で使います。ほかの環境では、`dotnet` で動く版を使います。2 つの版は同じ DLL を出力します。違いは時間だけで、`dotnet` で動く版は、1 プロジェクトにつき 1 秒ほど長くかかります

### 計装の有効・無効（`.rtd/instrument.props`）

デバッガ本体が、初めて起動したときに有効の状態で作るファイルです。書けるのは次の 3 つの値とコメントだけです。

```xml
<Project>
  <PropertyGroup>
    <RtdbAuto>true</RtdbAuto>
    <RtdbOnly></RtdbOnly>
    <RtdbExcept></RtdbExcept>
  </PropertyGroup>
</Project>
```

| 値 | 書くもの | 効き目 |
|---|---|---|
| `RtdbAuto` | `true` か `false` | `false` にすると、計装が無効になります |
| `RtdbOnly` | プロジェクトの名前（`;` で区切る） | 書いたプロジェクトだけを計装します。空なら、パッケージを追加したプロジェクトのうち、テストプロジェクト以外の全部が対象です。テストプロジェクトは、名前を書くと計装されます |
| `RtdbExcept` | プロジェクトの名前（`;` で区切る） | 書いたプロジェクトを計装から外します |

- このファイルは手元だけの設定で、git には入りません。消しても、デバッガ本体が次の起動のときに作り直します
- 3 つの値とコメントのほかのもの（ほかの要素・属性・`$(...)`）を書くと、ビルドはこのファイルを読まずに、警告 `RTDB004` を出します。ファイルに書かれた処理を、ビルドが実行しないようにするためです

このファイルだけでは計装されないビルド（Release・発行・CI・テストなど）があります。一覧は [対応環境と制約](environments.md)「計装されるビルド」にあります。

### 1 回のビルドだけ切り替える

ビルドのコマンドに `-p:RtdbInstrument=true` を付けると、ファイルの値や構成によらず、そのビルドでは計装が有効になります。`-p:RtdbInstrument=false` を付けると、計装が無効になります。

```
dotnet run -c Release -p:RtdbInstrument=true
```

## Unity のアプリを計装する

1. Package Manager の **+** → **Install package from tarball...** で、配布している `com.prota-p.realtimedebugger-<バージョン>.tgz` を選びます
2. リポジトリの中でデバッガ本体を起動します（`rtd`）
3. Player Settings の Resolution and Presentation で、**Run In Background** を有効にします
4. **Play** を押します

Unity がスクリプトをコンパイルするたびに、自動で計装されます。

- **計装されるもの**: `Assets/` の下のスクリプトです（asmdef のないものと、asmdef のあるアセンブリ）。Editor 用のコード・パッケージ・Unity 本体は計装されません
- **かかる時間**: 計装を行うツールは、.NET のアプリと同じ 2 つの版が入っています（上の「.NET のアプリを計装する」）。`dotnet` で動く版を使う環境では、計装は、コンパイルのたびにアセンブリ 1 つにつき 1 秒ほどかかります。失敗すると、Console にコンパイルエラーとして理由が出ます
- **`dotnet` が見つからないと Console に出たとき**: Unity のプロジェクトの `UserSettings/RealtimeDebugger/dotnet-path.txt` に、`dotnet` の実行ファイルのフルパスを 1 行で書きます
- **Player ビルド**: 既定では計装されません。計装するには、scripting define に `RTD_INSTRUMENT_PLAYER` を足します（Player Settings の Scripting Define Symbols か、`BuildPlayerOptions.extraScriptingDefines`）。計装した Player は、別の PC へ持っていっても観測できます。接続先は、Player を動かす PC の環境変数 `RTD_OBSERVATION_URL` で変えます

## AI エージェントに使わせる

デバッガは、起動のたびに `.rtd/SKILL.md` を書きます。AI エージェントが RealtimeDebugger を使うための skill のファイル（英語）で、HTTP API で観測点を置く手順と、記録の読み方をまとめてあります。

AI エージェントがこのファイルを読むように、リポジトリの AI 向けの指示のファイル（`CLAUDE.md`・`AGENTS.md` など）に、次のような 1 行を足します。

```
To investigate how the program runs, use RealtimeDebugger: read and follow .rtd/SKILL.md.
```

- ファイルは、別の場所へコピーせずに、`.rtd/` にあるものを AI エージェントに読ませます。デバッガが起動のたびにその版の中身で書き直すので、ツールを上げても手順が古くなりません
- 自分のメモは、`.rtd/` の中の別の名前のファイルに書きます。デバッガは、自身が書いたものでない `SKILL.md` を `SKILL.previous.md` へ移してから書き直します

## ビルドが出すエラーと警告

計装された DLL が、気づかないうちに外へ出るのを防ぐための検査です。

| 番号 | 出るとき | どうすればよいか |
|---|---|---|
| `RTDB001`（エラー） | 計装を指定したのに、中間出力のフォルダの設定が上書きされていて、計装された DLL がふだんの `obj/` に入ってしまうとき | メッセージが挙げる設定（`IntermediateOutputPath` など）の上書きをやめます |
| `RTDB002`（エラー） | 発行やパッケージ化に計装された DLL が入るのに、そのビルドで `-p:RtdbInstrument=true` を指定していないとき | 計装なしで発行します（`-p:RtdbInstrument=false`）。計装つきで出したいときは `-p:RtdbInstrument=true` を付けます |
| `RTDB003`（警告） | `-p:RtdbInstrument=true` を付けたので、発行やパッケージ化に計装された DLL が入るとき | 意図したとおりなら、何もしません |
| `RTDB004`（警告） | `.rtd/instrument.props` に、3 つの値とコメントのほかのものが書かれていて、読まれなかったとき | ファイルを直します。消して `rtd` を起動し直しても作り直されます |

ビルドは、Native AOT 版を起動できなかったときに、`the ahead-of-time rewriter could not run here` というメッセージを出力します。たとえば、PC のセキュリティの設定が実行を止めたときです。ビルドは止まらず、`dotnet` で動く版で計装します。Unity は、同じ内容を Console の警告として表示します。

このメッセージが毎回出力されるときは、ビルドに `-p:RtdbUseNativeTransformer=false` を付けるか、同じ値をプロジェクトファイルに書きます。ビルドは、最初から `dotnet` で動く版を使います。

## 計装したビルドと記録に入るもの

- **計装したビルドには、ソースコードのコピーが入ります。** デバッガが画面にコードを出すためです。ビルドを受け取った人は、そのソースも受け取ります。計装したビルドは開発用にとどめ、本番には使わないでください。コピーを入れないときは、ビルドに `-p:RtdbEmbedSourceSnapshot=false` を付けます。計装済みの DLL は書き換え直されないので、この指定は、プロジェクトをコンパイルし直したとき（`dotnet build --no-incremental` など）に効きます
- **計装したビルドは、別の PC へコピーしても観測できます。** デバッグ対象は、デバッガに接続したときに、ビルド時のソースコードと文の位置の情報をデバッガへ送ります
- **記録には、秘密の値が入ることがあります。** 観測したコードがパスワードや接続文字列を扱っていれば、その値が `.rtd/session/` と `.rtd/recordings/` に残ります。この 2 つのフォルダは git に入りません（観測設定のフォルダ `.rtd/config/` は git に入れられます）。記録を人に渡す前に中身を確かめ、秘密を扱う文には Tracepoint を置かないでください
