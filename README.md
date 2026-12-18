# evtx2txt

Windows のイベントログは、そのままでは AI ノートブックに読み込めず、`wevtutil` や
PowerShell で書き出しても XML が巨大で語数上限を超えがちです。`evtx2txt` は
イベントログ（`.evtx` / `.etl`）、Excel ワークブック（`.xlsx`）、設定・構成テキストを
一括で UTF-8 (BOM 付き) の `.txt` に変換し、ノートブックの上限に合わせて自動分割します。

- ネットワーク送信は一切行いません（外部通信なし・オフライン動作）
- 入力ファイルを変更・削除しません（読み取り専用）
- 出力は `.txt` のみ（UTF-8 BOM・CRLF）
- Gemini Notebook（GWS 100 Plus 以上 / 100 ソース）と Copilot Notebooks
  （M365 Enterprise / 300 ソース）の上限に合わせて自動分割します
- 最小コマンド: `evtx2txt C:\Logs\System.evtx`

## インストール

インストーラーはありません。Releases から OS / CPU に合うアーカイブをダウンロードして
展開するだけです（管理者権限不要、.NET ランタイムのインストールも不要）。
Windows 版は `evtx2txt.exe` と DLL 一式を同じフォルダーに置く構成です
（DLL を exe に内包する単一ファイル形式は使いません）。

| OS / CPU | ファイル |
|---|---|
| Windows x64 | `evtx2txt-win-x64.zip` |
| Windows ARM64 | `evtx2txt-win-arm64.zip` |
| Linux x64 | `evtx2txt-linux-x64.tar.gz` |
| Linux ARM64 | `evtx2txt-linux-arm64.tar.gz` |
| macOS Apple Silicon | `evtx2txt-osx-arm64.tar.gz` |
| macOS Intel | `evtx2txt-osx-x64.tar.gz` |

Windows（PowerShell）:

```powershell
Expand-Archive evtx2txt-win-x64.zip -DestinationPath "$env:LOCALAPPDATA\evtx2txt"
& "$env:LOCALAPPDATA\evtx2txt\evtx2txt.exe" --version
```

PATH に追加しておくと、どこからでも `evtx2txt` で呼べます。

```powershell
[Environment]::SetEnvironmentVariable(
  'Path', "$env:Path;$env:LOCALAPPDATA\evtx2txt", 'User')
```

Linux / macOS:

```bash
tar -xzf evtx2txt-linux-x64.tar.gz -C ~/.local/bin
chmod +x ~/.local/bin/evtx2txt
evtx2txt --version
```

macOS で「開発元を確認できません」と表示された場合は
`xattr -d com.apple.quarantine ~/.local/bin/evtx2txt` を実行してください。

### ダウンロードの検証

各リリースには `SHA256SUMS.txt` とビルド来歴（GitHub Artifact Attestations）が付きます。

```powershell
Get-FileHash .\evtx2txt-win-x64.zip -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

```bash
sha256sum -c SHA256SUMS.txt --ignore-missing
gh attestation verify evtx2txt-win-x64.zip -R yura-koizumi/evtx2txt
```

### Windows Defender の誤検知について

v0.1.1 以前の Windows 版は、DLL を exe に内包する .NET の単一ファイル形式で配布して
いました。未署名の自己展開バイナリに対する汎用ヒューリスティックにより、
`Trojan:Win32/Tisifi.RR!MTB`（検知パス `evtx2txt.exe->(EXEEmb)`）として誤検知される
ことがあります。本ツールはネットワーク通信を行わず、ソースは公開されています。

v0.1.2 以降の Windows 版は DLL を exe の横に置くフォルダー構成に変更しています。

- 誤検知された場合は、まず SHA256 が `SHA256SUMS.txt` と一致することを確認してください
- v0.1.2 以降の Windows 版を利用してください
- 解決しない場合は Microsoft へ誤検知を報告できます:
  https://www.microsoft.com/en-us/wdsi/filesubmission
- Windows セキュリティのリアルタイム保護は無効にしないでください

ソースからビルドする手順は「開発」を参照してください。

## 使い方

```
evtx2txt <入力...> [オプション]
```

例:

```
evtx2txt C:\Logs\System.evtx
evtx2txt C:\Collected\Logs --out D:\Out
evtx2txt C:\Collected\Logs --mode both --target copilot
```

エクスプローラーから exe にファイル／フォルダをドラッグ＆ドロップしても実行できます
（一時コンソール起動時のみ、終了前に Enter 待ちで結果を確認できます）。

### 主なオプション

| オプション | 既定 | 説明 |
|---|---|---|
| `--target notebook\|gemini\|copilot` | `notebook` | ソース数上限のプリセット（notebook/gemini=100、copilot=300） |
| `-o, --out <DIR>` | 第 1 入力の親 | 出力ベースフォルダ |
| `--mode all\|errors\|both` | `all` | `errors` は Level 1–3（重大・エラー・警告）のみ。`both` は `all/` と `errors/` を別々に出力 |
| `--from <日時>` | なし | この日時以降のイベントのみ（UTC。日付のみは 00:00 から） |
| `--to <日時>` | なし | この日時以前のイベントのみ（UTC。日付のみはその日全体） |
| `--event-id <N,...>` | なし | EventID で抽出（0〜65535、カンマ区切り・複数指定可） |
| `--provider <名前,...>` | なし | Provider で抽出（完全一致・大文字小文字無視、カンマ区切り・複数指定可） |
| `--max-words <N>` | 400000 | 1 ファイルの推定語数上限（0 で無効） |
| `--max-size <100MB>` | 100MB | 1 ファイルのサイズ上限（0 で無効） |
| `--max-sources <N>` | 100 | バッチ内の総ファイル数上限（索引込み、0 で無効） |
| `--max-batch-words <N>` | 20000000 | バッチの累積推定語数上限（0 で無効） |
| `--text-ext <.xml,.ini,...>` | `.xml .html .htm .reg .inf .ini .cfg .conf .config .properties .json .jsonc .yaml .yml .toml .log .tsv .sql .ps1 .psm1 .psd1 .py .bat .cmd .sh .bash .vbs .xlsx` | テキスト／表計算として変換する拡張子（上書き） |
| `--no-recurse` | false | サブフォルダを探索しない |
| `--exclude-text-on-errors` | false | `--mode errors` でテキスト系を除外 |
| `--parallel <N>` | min(CPU, 4) | 変換の並列度（0 で自動） |
| `--no-index` | false | `00_INDEX.txt` を生成しない |
| `--json` | false | 結果サマリを JSON で stdout に出力 |
| `--quiet` | false | 進捗ログを抑制（警告・エラーは stderr に残す） |
| `--dry-run` | false | 対象一覧のみ表示し、書き込みしない |
| `--force-reconvert` | false | 過去の出力フォルダ（`Converted_XmlTxt_*`）も対象にする |
| `--skip-hidden` | false | 隠し・システムファイルを除外 |
| `--pause` / `--no-pause` | 自動 | 処理後の Enter 待ちを強制 / 抑止 |
| `--version`, `-h`, `--help` | — | バージョン / ヘルプ |

### イベントの抽出条件

`--from` / `--to` / `--event-id` / `--provider` は **イベントログ（`.evtx` / `.etl`）のレコードにのみ**
適用されます。テキスト・`.xlsx` はイベント時刻を持たないため、条件を指定しても常に変換されます。

```
evtx2txt C:\Collected\Logs --from 2026-12-01 --to 2026-12-17 --event-id 4624,4625
evtx2txt C:\Logs\System.evtx --from "2026-12-17T09:00:00+09:00" --to "2026-12-17T18:00:00+09:00"
evtx2txt C:\Logs\Security.evtx --provider Microsoft-Windows-Security-Auditing
```

- 日時は UTC 基準です。`Z` や `+09:00` などのオフセットは UTC に変換し、省略時は UTC として扱います。
- 範囲は **両端を含みます**。`--from` はその日時以降、`--to` はその日時以前です。
- 日付のみを指定した場合、`--from 2026-12-01` は 12-01 00:00:00 UTC から、
  `--to 2026-12-17` は **12-17 の終わりまで**（23:59:59.9999999 UTC まで）を含みます。
- 時刻を持たないイベントは、`--from` / `--to` を指定したときだけ不一致として除外されます。
- `--event-id` は 0〜65535 の整数、`--provider` は完全一致（大文字小文字は区別しない）です。
  どちらもカンマ区切りで複数指定でき、`--event-id 4624 --event-id 4625` のように繰り返しても指定できます。
- 複数条件はすべて AND で評価します。`--mode both` では両バリアントに適用され、`errors` は
  さらに Level 1–3 と積集合になります。
- 条件に一致するイベントが 0 件の入力は失敗ではなく `FILTERED_OUT`（終了コード 0）になります。
- `--from` が `--to` より後の場合は引数エラー（終了コード 2）です。
- 条件を指定したときだけ、`00_INDEX.txt` に抽出条件を追記します（未指定時の出力は従来どおり）。

### 対応拡張子と `.xlsx` の扱い

`.txt` / `.md` / `.csv` は Gemini Notebook・Copilot Workspaces の両方が直接受け付けるため既定対象外です（`.csv` の直接対応は Copilot 側が 2026 年 10 月にロールアウト済み）。`.env` など秘密情報を含みやすいファイルも既定対象外なので、必要な場合だけ `--text-ext` で追加してください。

`.xlsx` は Gemini Notebook では直接アップロードできないため、外部ライブラリなしでシートをテキスト抽出して `.txt` にします。

- 対応: 共有文字列・インライン文字列・数値・真偽値・エラー値・数式のキャッシュ値・日付書式のシリアル値
- 出力形式: `===== Sheet: シート名 =====` の見出しに続けて、行ごとにタブ区切りのセル値
- 再現しないもの: 書式・色・結合セルの見た目・数式そのもの・グラフ・画像・コメント・非表示シート
- 暗号化されたブックや旧形式 `.xls` には対応しません（読み取り失敗 `READ_ERROR` になります）

悪意ある `.xlsx` 対策として次の上限を設けています（超過は `READ_ERROR`）。

- ZIP エントリ数 10,000 / 1 エントリの展開後サイズ 512MB / 合計展開後サイズ 1GB
- `workbook.xml` などメタデータ XML は 32MB まで
- 共有文字列 200 万件・合計 1 億文字まで
- XML のネスト 64 段まで、DTD は禁止

### 安全性とファイル走査の制限

- シンボリックリンク・ジャンクションはたどりません（循環や入力外の読み取りを防止）
- 出力ベースが入力フォルダの内側にある場合、その出力先配下は走査しません
- 作業用ステージング（`.evtx2txt_<guid>`）配下は常に走査しません
- 変換中に 1 ファイルが開けない・壊れている場合は、そのファイルだけを `READ_ERROR`
  として記録し、残りのファイルの変換を続けます
- `.evtx` は 1 レコードが壊れていてもファイル全体を止めず、壊れたレコード数を
  索引と `damagedRecords` に記録します

### 出力構造

`--mode all`（既定）:

```
Converted_XmlTxt_YYYYMMDD_HHMMSS_PID/
├─ 00_INDEX.txt          ← 全体サマリ（人間向け。アップロード不要）
├─ batch01/              ← このフォルダの中身を 1 冊のノートブックに投入
│  ├─ 00_INDEX.txt       ← バッチ内の集計・ファイル一覧（AI に最初に読ませる）
│  ├─ ServerA_System_evtx.txt
│  └─ ...
└─ batch02/
```

`--mode both` では `all/` と `errors/` に分かれます。同じノートブックに
同じイベントが二重に入らないよう、投入するのはどちらか一方にしてください。

バッチ内の `00_INDEX.txt` には次が含まれます。

- バッチの集計（ファイル数、イベント数、レベル内訳、累積語数、区切りの理由）
- 優先確認ファイル（重大・エラー・警告を含むファイルを重要度順）
- 全生成 TXT ファイル一覧
- EventID / Provider / 時間帯（UTC）別の集計
- 空・該当なしの入力と失敗ファイルの一覧（理由コード付き）

`batchNN/` 配下の内容は、同じ入力と同じ引数なら実行ごとにバイト単位で一致します
（実行日時・ローカル絶対パスは含みません）。

### 空入力・空出力の扱い

0 バイトの入力、実質空のテキスト、イベント 0 件のログなどは失敗にせず
スキップとして記録します（終了コード 0）。理由コードは `SRC_EMPTY` /
`SRC_BLANK` / `NO_EVENTS` / `FILTERED_OUT`（絞り込みで 0 件）で、失敗扱いは
`ENCODE_UNKNOWN`（文字コード判定不能）と `READ_ERROR`（読み取り例外）です。
0 バイト・BOM のみ・空白のみの出力ファイルは作りません。実データが 1 件も
生成されなかった場合は出力フォルダ自体を作りません。

`--json` の出力は次の件数関係を満たします。

- `inputs.total == inputs.succeeded + inputs.skipped + inputs.failed`
- `inputs.failed == failedInputs.length`
- `inputs.skipped == globalSkips.length + (全バリアントで FILTERED_OUT だった入力数)`
- 抽出条件を指定した場合のみ `filter` がオブジェクトになり、`fromUtc` / `toUtc`（UTC・両端含む）・
  `eventIds`・`providers` を含みます。未指定時は `filter` は `null` です。

### 終了コード

| code | 意味 |
|---|---|
| 0 | 全件成功（スキップ・壊れたレコードの読み飛ばしを含む） |
| 1 | 一部失敗（成功と失敗が混在） |
| 2 | 引数・入力パス・出力先のエラー |
| 3 | 全件失敗 |

### プラットフォームごとの注意

| 形式 | Windows | Linux | macOS |
|---|---|---|---|
| `.evtx` | 対応 | 対応 | 対応 |
| `.etl` | 対応（`tracerpt.exe`） | `READ_ERROR` | `READ_ERROR` |
| `.xlsx` | 対応 | 対応 | 対応 |
| テキスト系 | 対応 | 対応 | 対応 |

- `.etl` の読み取りは Windows の `tracerpt.exe` に委譲するため **Windows のみ**対応です
  （Linux / macOS では `.etl` は `READ_ERROR` になります）。
- テキストの文字コードは BOM → UTF-16 の NUL 周期 → バイナリ判定 → 厳格 UTF-8 →
  厳格 CP932 の順で判定します。BOM のない UTF-16 で NUL を含まない内容（日本語だけの
  UTF-16LE など）は判別できないため `ENCODE_UNKNOWN` になります。
- 各種形式の対応状況の調査メモは `docs/notebook-formats.md` を参照してください。

## 開発

必要環境: .NET SDK 10.0 以降（`global.json` は 10.0.100 / `latestMajor`）

```
dotnet build evtx2txt.slnx -c Release
dotnet test --project tests/Evtx2Txt.Core.Tests/Evtx2Txt.Core.Tests.csproj
```

### 配布用ビルド

Windows（フォルダー構成。`evtx2txt.exe` と同じフォルダーに DLL を配置）:

```
dotnet publish src/Evtx2Txt.Cli/Evtx2Txt.Cli.csproj -c Release ^
  -r win-x64 --self-contained true -p:PublishSingleFile=false ^
  -p:DebugType=None -p:DebugSymbols=false -o publish/win-x64
```

Linux / macOS（単一ファイル）:

```
dotnet publish src/Evtx2Txt.Cli/Evtx2Txt.Cli.csproj -c Release ^
  -r linux-x64 --self-contained true -p:PublishSingleFile=true ^
  -p:DebugType=None -p:DebugSymbols=false -o publish/linux-x64
```

`win-x64` / `win-arm64` / `linux-x64` / `linux-arm64` / `osx-arm64` / `osx-x64` を対象に
できます。リリースワークフローでは Windows のみ `PublishSingleFile=false` でビルドし、
publish 出力一式を zip 化します。

## リポジトリ構成

- `src/Evtx2Txt.Core` — パイプライン、文字コード判定、分割ライタ、バッチ割当、索引
- `src/Evtx2Txt.Readers` — `.evtx` リーダ（vendored parser）と `.etl` リーダ（tracerpt）
- `src/Evtx2Txt.Evtx` — `EricZimmerman/evtx` の MIT 部分を vendoring したパーサ
- `src/Evtx2Txt.Cli` — CLI・引数解析・JSON 出力・自動ポーズ
- `tests/Evtx2Txt.Core.Tests` — xUnit + Shouldly のテスト
- `docs` — 検証・ライセンスのメモ

## ライセンス

MIT License（`LICENSE` を参照）。同梱する第三者のライセンスは
`THIRD-PARTY-NOTICES.txt` を参照してください。
