#!/usr/bin/env bash
# 依存パッケージに許可されないライセンスのもの（独自ライセンス・コピーレフト等）が
# 混入していないかを簡易検査する。
set -euo pipefail

dotnet list evtx2txt.slnx package --include-transitive > /tmp/evtx2txt-deps.txt
cat /tmp/evtx2txt-deps.txt

if grep -Eiq 'ServiceStack|FluentAssertions|YamlDotNet|FluentValidation|Serilog' /tmp/evtx2txt-deps.txt; then
  echo "ERROR: forbidden or non-approved dependency detected" >&2
  exit 1
fi

# 配布プロジェクトの推移依存は MIT の System.Text.Encoding.CodePages のみを許可する
dotnet list src/Evtx2Txt.Cli/Evtx2Txt.Cli.csproj package --include-transitive > /tmp/evtx2txt-runtime-deps.txt
unexpected="$(grep -E '^[[:space:]]*>[[:space:]]+' /tmp/evtx2txt-runtime-deps.txt \
  | grep -Ev 'System\.Text\.Encoding\.CodePages' || true)"
if [ -n "$unexpected" ]; then
  echo "ERROR: unexpected runtime dependency (review license):" >&2
  echo "$unexpected" >&2
  exit 1
fi

echo "dependency check OK"
