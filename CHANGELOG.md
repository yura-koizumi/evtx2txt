# Changelog

## v0.1.0 (2026-12-17)

初回リリース。

### 追加

- `.evtx` / `.etl` / テキスト系（`.xml` `.html` `.htm` `.reg` `.inf` `.ini` `.cfg` `.conf`
  `.config` `.properties` `.json` `.jsonc` `.yaml` `.yml` `.toml` `.log` `.tsv`
  `.sql` `.ps1` `.psm1` `.psd1` `.py` `.bat` `.cmd` `.sh` `.bash` `.vbs` `.xlsx`）を
  UTF-8 BOM 付き `.txt` に変換する `evtx2txt` CLI
- `.xlsx` はシートごとにタブ区切りテキストへ抽出（共有文字列・数値・真偽値・エラー・
  数式のキャッシュ値・日付書式に対応。書式・グラフ・画像などは再現しない）
- 語数（既定 400,000 語）・サイズ（既定 100MB）の早い方によるファイル分割
- バッチ分割（既定 99 データファイル + 索引 = 100 ソース、累積 2,000 万語）
- `--target notebook|gemini|copilot` によるソース数上限の切替
- `--mode all|errors|both`（`both` は 1 回の読み取りで `all/` と `errors/` に振り分け）
- 決定論的な `00_INDEX.txt`（相対パスのみ、実行日時・絶対パスを含まない）と
  EventID / Provider / 時間帯（UTC）集計
- 空入力・0 件イベント・絞り込み 0 件・エンコード不明・読み取り失敗の理由コードと
  `--json` 出力契約
- 遅延オープンにより 0 バイト・BOM のみ・空白のみの出力ファイルを作らない
- エクスプローラーからのドラッグ＆ドロップ起動と自動ポーズ（Windows の一時コンソール時のみ）
- 単一ファイル・自己完結 publish（win-x64 / win-arm64 / linux-x64 / osx-arm64）

### 既知の制約

- `.etl` の読み取りは Windows の `tracerpt.exe` に依存（Linux / macOS では不可）
- 出力・メッセージは日本語のみ
- 語数は推定値であり、Gemini の実表示語数との校正は未実施
- 旧 PowerShell 版は試作のため削除
