# Contributing

Issue・Pull Request を歓迎します。

## 開発環境

- .NET SDK 10.0 以降（`global.json` は `10.0.100` / `latestMajor`）
- Windows / Linux / macOS

## ビルドとテスト

```
dotnet build evtx2txt.slnx -c Release
dotnet test --project tests/Evtx2Txt.Core.Tests/Evtx2Txt.Core.Tests.csproj -c Release
```

テストは xUnit v3（Microsoft Testing Platform）を使います。`dotnet test` は
`global.json` の `"test": { "runner": "Microsoft.Testing.Platform" }` で実行されます。

## 守るべき方針

- 出力は `.txt`（UTF-8 BOM・CRLF）のみ。0 バイト・BOM のみ・空白のみのファイルを
  作らないこと。
- `batchNN/` 配下は決定論（実行日時・処理時間・ローカル絶対パスを含めない）を保つこと。
- 依存ライブラリは MIT / Apache-2.0 / BSD のみ。独自ライセンスやコピーレフトの
  パッケージを追加しないこと。
- 依存バージョンは `Directory.Packages.props` で管理する。
- `evtx` の vendored コードを更新する場合は、上流のコミットと変更点を
  `THIRD-PARTY-NOTICES.txt` と `docs/licensing-notes.md` に追記すること。

## コミット・PR

- 変更内容と理由を簡潔に書いてください。
- テストを追加・更新し、`dotnet test` が通ることを確認してください。
- 出力の仕様を変える場合は `README.md` と `docs/` を更新してください。
