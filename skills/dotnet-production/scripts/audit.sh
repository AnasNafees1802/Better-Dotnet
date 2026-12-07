#!/usr/bin/env bash
# Bash wrapper: full audit of a .NET repo (static scan + build + tests + package health).
# Usage: ./audit.sh <repo> [outDir] [--skip-tests]
# Exit code: non-zero if the build or tests fail, vulnerable packages exist, or the scan has High+ findings.
set -uo pipefail
REPO="$1"; OUT="${2:-$REPO/audit-out}"; SKIP="${3:-}"
HERE="$(cd "$(dirname "$0")" && pwd)"
FAIL=()
mkdir -p "$OUT"
step() { local name="$1" file="$2"; shift 2; echo "== $name"; "$@" > "$OUT/$file" 2>&1; local rc=$?; tail -n 6 "$OUT/$file" | sed 's/^/   /'; [ $rc -ne 0 ] && FAIL+=("$name (exit $rc)"); return 0; }
step "Static scan" static.txt dotnet run "$HERE/dotnet-audit.cs" -- "$REPO" --md "$OUT/static.md" --json "$OUT/static.json" --fail-on high
cd "$REPO"
step "Build (Release)" build.txt dotnet build -c Release
[ "$SKIP" != "--skip-tests" ] && step "Tests" test.txt dotnet test
step "Vulnerable packages" vulnerable.json dotnet list package --vulnerable --include-transitive --format json
if grep -q '"vulnerabilities"' "$OUT/vulnerable.json"; then FAIL+=("Vulnerable packages"); fi
step "Deprecated packages" deprecated.txt dotnet list package --deprecated
step "Outdated packages" outdated.txt dotnet list package --outdated
echo "Reports in $OUT"
if [ ${#FAIL[@]} -gt 0 ]; then echo "FAILED: ${FAIL[*]}"; exit 1; fi
echo "All audit gates passed."