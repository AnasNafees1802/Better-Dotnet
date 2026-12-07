#!/usr/bin/env bash
# Regression tests for dotnet-audit.cs (bash mirror of selftest.ps1). Requires jq. Exit 0 = all expectations met.
set -uo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; FX="$HERE/selftest/fixture"; JSON="$(mktemp)"
dotnet run "$HERE/dotnet-audit.cs" -- "$FX" --json "$JSON" --fail-on none > /dev/null || { echo "scanner failed"; exit 1; }
FAIL=0
while IFS= read -r line; do
  [[ -z "$line" || "$line" == \#* ]] && continue
  op="${line%% *}"; rest="${line#* }"; rule="${rest%% *}"; target="${rest#* }"; [ "$target" = "$rest" ] && target=""
  case "$op" in
    "!") if grep -qF -- "$rule${target:+ $target}" "$JSON"; then ok=0; else ok=1; fi ;;
    "=") n=$(jq --arg r "$rule" '[.findings[] | select(.Rule == $r)] | length' "$JSON"); [ "$n" -eq "$target" ] && ok=1 || ok=0 ;;
    *) file="${target%%|*}"; snip=""; [[ "$target" == *"|"* ]] && snip="${target#*|}"
       n=$(jq --arg r "$rule" --arg f "$file" --arg s "$snip" '[.findings[] | select(.Rule == $r and .File == $f and (.Snippet | contains($s)))] | length' "$JSON")
       if [ "$op" = "+" ]; then [ "$n" -gt 0 ] && ok=1 || ok=0; else [ "$n" -eq 0 ] && ok=1 || ok=0; fi ;;
  esac
  if [ $ok -eq 1 ]; then echo "ok    $line"; else echo "FAIL  $line"; FAIL=$((FAIL+1)); fi
done < "$FX/expected.txt"
rm -f "$JSON"
[ $FAIL -eq 0 ] && echo "All scanner expectations met." || { echo "$FAIL expectation(s) failed"; exit 1; }