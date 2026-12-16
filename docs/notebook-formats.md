# ノートブック製品の対応形式メモ（2026-12-16 確認）

## Gemini Notebook（旧 NotebookLM）

公式ヘルプ「Add or discover new sources for your notebook」の記載:

- 対応: PDF, `.txt`, `.md`, `.csv`, `.docx`, `.pptx`, ePub、Google Docs / Slides / Sheets、音声、画像、Web URL、YouTube URL
- `.xlsx` は通常のアップロード一覧に記載なし（Google Sheets 経由なら可）
- `.log` / `.tsv` / `.json` / `.yaml` / `.xml` / `.html` / `.ps1` / `.py` は非対応
- 参考: https://support.google.com/gemininotebook/answer/16215270

なお Google Cloud の「Gemini Notebook for business」向け資料には `.xlsx` 対応の記載があるが、
通常の Gemini Notebook ヘルプには無いため、環境依存として扱う。

## Copilot Notebooks（2026 年 10 月から Copilot Workspaces）

公式サポートの記載は更新タイミングにより不整合がある。

- 「Get answers and insights about your Microsoft Copilot Notebook」（Last updated: November 2026）:
  - 対応: `.docx`, `.pptx`, `.xlsx`, `.pdf`, `.loop`, `.page`, OneNote, `.txt`, `.md`
  - Coming Soon として `.csv`, `.tsv`, `.png`, `.jpg` が残っている
- Microsoft 365 Roadmap RM569210（2026-10-23 に Launched / GA 2026 年 10 月）:
  - Copilot Notebooks で `.csv` / `.tsv` が知識ソースとして利用可能
- Microsoft 公式ブログ「Microsoft Copilot の新機能 | 2026 年 10 月」（2026-11-06）:
  - Copilot Workspaces で JPG / PNG / CSV / TSV の参照対応が 10 月にロールアウト
- 「File formats supported by Microsoft Copilot」は `.log` や `.json` 等も挙げているが、
  これは Copilot Chat / Pages / Notebooks / Create 全体向けの一覧であり、ノートブック固有の
  公式一覧には `.log` の記載がない。

## evtx2txt の既定対象の判断

| 拡張子 | 判断 | 理由 |
|---|---|---|
| `.csv` | 変換しない | Gemini Notebook・Copilot Workspaces の両方が直接対応（2026-10 以降） |
| `.tsv` | 変換する | Gemini Notebook は非対応。Copilot は対応済みだが両方で使うため |
| `.log` | 変換する | Gemini Notebook は非対応。Copilot のノートブック固有一覧にも記載なし |
| `.xlsx` | 変換する | Gemini Notebook は非対応、Copilot は対応。シートをタブ区切りテキストに抽出して両方で読めるようにする |
| `.txt` / `.md` | 変換しない | 両製品が直接対応 |
