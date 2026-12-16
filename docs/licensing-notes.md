# ライセンス・調達メモ（M0 実測）

## 配布物に含まれる依存

| コンポーネント | バージョン / コミット | ライセンス | 調達方法 |
|---|---|---|---|
| `System.Text.Encoding.CodePages` | 11.0.1 | MIT | NuGet（推移依存） |
| `evtx`（Eric Zimmerman） | `d1364c1e59cc124d24643106cae7615476946372` | MIT | `src/Evtx2Txt.Evtx/Vendored` に vendoring |

`dotnet list src/Evtx2Txt.Cli/Evtx2Txt.Cli.csproj package --include-transitive` の
結果、NuGet の推移依存は `System.Text.Encoding.CodePages` のみ。

### テスト専用（配布しない）

`xunit.v3`（Apache-2.0）、`Shouldly`（BSD-3-Clause）。

## vendoring の経緯

- NuGet の `evtx` パッケージは `ServiceStack.Text` に依存する。ServiceStack.Text は
  MIT ではなく独自の制限付きライセンスのため、MIT 配布と両立しない。
- 上流 `evtx` の `EventLog.cs` / `ChunkInfo.cs` / `EventRecord.cs` /
  `EventLogParseException.cs` / `BinXml/*` を vendoring し、Map・RenderingInfo・
  ログ・CRC32 などの依存を除去した。CRC32 は `Vendored/Support.cs` の IEEE 実装に置換。
- 上流の修正を取り込む場合は上記コミットとの差分をレビューする（半期ごとの想定）。

## 単一ファイル publish の実測（win-x64 / .NET 10）

```
dotnet publish src/Evtx2Txt.Cli/Evtx2Txt.Cli.csproj -c Release -r win-x64 ^
  --self-contained true -p:PublishSingleFile=true -p:DebugType=None -o publish/win-x64
```

- 出力: `evtx2txt.exe` のみ（約 73.6 MB、DebugType=None で pdb なし）
- `msdia140.dll` / `KernelTraceControl.dll` 等のネイティブ DLL は同梱されない
- `.etl` は `Microsoft.Diagnostics.Tracing.TraceEvent` ではなく、Windows 標準の
  `tracerpt.exe` に委譲する。ネイティブ DLL を同梱せず単一 exe を維持するため。
  その代償として `.etl` は Windows 限定。
- NativeAOT は未検証（v0.1 では通常の single-file self-contained を採用）。
