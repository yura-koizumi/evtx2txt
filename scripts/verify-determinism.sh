#!/usr/bin/env bash
# 同じ入力・同じ引数で 2 回実行し、batchNN 配下（索引含む）の SHA256 が一致することと、
# バッチ索引に実行日時・処理時間・ローカル絶対パスが含まれないことを確認する。
set -euo pipefail

CONFIG="${1:-Release}"
DLL="src/Evtx2Txt.Cli/bin/${CONFIG}/net10.0/evtx2txt.dll"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

mkdir -p "$WORK/in/sub"
printf 'key=value\n設定=有効\n' > "$WORK/in/policy.ini"
printf '<root><item>日本語テスト</item></root>\n' > "$WORK/in/config.xml"
printf 'nested=true\n' > "$WORK/in/sub/server.cfg"

dotnet "$DLL" "$WORK/in" --out "$WORK/out1" --mode both --quiet --no-pause
dotnet "$DLL" "$WORK/in" --out "$WORK/out2" --mode both --quiet --no-pause

r1="$(find "$WORK/out1" -mindepth 1 -maxdepth 1 -type d -name 'Converted_XmlTxt_*' | head -n 1)"
r2="$(find "$WORK/out2" -mindepth 1 -maxdepth 1 -type d -name 'Converted_XmlTxt_*' | head -n 1)"
if [ -z "$r1" ] || [ -z "$r2" ]; then
  echo "ERROR: output folder was not created" >&2
  exit 1
fi

list_hashes() {
  local root="$1"
  (
    cd "$root"
    find . -type f -path '*/batch*' -print0 | sort -z | xargs -0 sha256sum
  )
}

list_hashes "$r1" > "$WORK/hashes1.txt"
list_hashes "$r2" > "$WORK/hashes2.txt"

if [ ! -s "$WORK/hashes1.txt" ]; then
  echo "ERROR: no batch files were produced" >&2
  exit 1
fi

if ! diff -u "$WORK/hashes1.txt" "$WORK/hashes2.txt"; then
  echo "ERROR: batch contents differ between two runs" >&2
  exit 1
fi

bad="$(find "$r1" -type d -name 'batch*' -exec grep -R -l -F \
    -e "$WORK" -e "生成日時" -e "処理時間" {} + || true)"
if [ -n "$bad" ]; then
  echo "ERROR: batch index contains non-deterministic content: $bad" >&2
  exit 1
fi

echo "determinism check OK ($(wc -l < "$WORK/hashes1.txt") files)"
