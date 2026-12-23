#!/usr/bin/env bash
set -euo pipefail

usage="Usage: scripts/coverage.sh [--no-report]"
build_report=true

for arg in "$@"; do
  case "$arg" in
    --no-report) build_report=false ;;
    *)
      echo "[coverage] Unknown argument: $arg" >&2
      echo "$usage" >&2
      exit 2
      ;;
  esac
done

cd "$(dirname "$0")/.."

rm -rf coverage
dotnet tool restore

dotnet test tests/SavingsTracker.Tests/SavingsTracker.Tests.fsproj \
  --configuration Release \
  --settings coverlet.runsettings \
  --collect "XPlat Code Coverage" \
  --results-directory coverage

if [ "$build_report" = false ]; then
  exit 0
fi

dotnet reportgenerator \
  "-reports:coverage/*/coverage.cobertura.xml" \
  "-targetdir:coverage/report" \
  "-reporttypes:Html;TextSummary"

cat coverage/report/Summary.txt
echo "[coverage] HTML report: $PWD/coverage/report/index.html"
