#!/usr/bin/env bash
# Headless self-test of LightCalcs — no Revit, no Windows, no user input.
#   1. unit tests                    (LightCalcs.Tests)
#   2. XAML checks                   (resource keys, styles, handlers, bindings, icons; scripts/xamlcheck.py)
#   3. text checks                   (every text of the window has its Estonian; scripts/textcheck.py)
#   4. plugin compile check          (all Revit/WPF code, net48 + net8.0-windows)
#   5. scenario harness + images     (LightCalcs.Harness → $OUT/report.md, *.png, PDF reports in English)
#   6. scenario harness, Estonian    (the same with --report-lang et → $OUT-et/; the synthetic-data notice in Estonian)
# Usage: scripts/selftest.sh [output-dir]      Exit code is non-zero if any step fails.
set -uo pipefail
cd "$(dirname "$0")/.."
OUT="${1:-harness-output}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

if ! command -v dotnet >/dev/null 2>&1; then
  echo "dotnet SDK not found (Linux: apt-get install -y dotnet-sdk-8.0)" >&2
  exit 2
fi

status=0
step() {
  local name="$1"; shift
  echo "::: $name"
  if "$@"; then echo "::: $name — OK"; else echo "::: $name — FAILED"; status=1; fi
}

step "unit tests" dotnet test LightCalcs.Tests/LightCalcs.Tests.csproj --nologo -v q
step "xaml checks" python3 scripts/xamlcheck.py
step "text checks" python3 scripts/textcheck.py
step "plugin compile check" bash -c \
  'dotnet build LightCalcs.CompileCheck/LightCalcs.CompileCheck.csproj -p:EnableWindowsTargeting=true -nologo -v q 2>&1 | grep -E "error|Build succeeded|Error\(s\)" | sort -u; exit ${PIPESTATUS[0]}'
step "scenario harness" dotnet run -c Release --project LightCalcs.Harness -- --out "$OUT" --report
step "scenario harness (Estonian report)" dotnet run -c Release --no-build --project LightCalcs.Harness -- --out "$OUT-et" --report-lang et

echo
echo "Report: $OUT/report.md   Images: $OUT/<scenario>/*.png   PDF: $OUT/<scenario>/report.pdf, $OUT/report_all.pdf"
echo "Estonian report run: $OUT-et/report.md"
exit $status
