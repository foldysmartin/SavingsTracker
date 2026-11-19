#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/.."

if [ -f SavingsTracker.slnx ]; then
  echo "[post-create] Restoring and building solution..."
  dotnet restore SavingsTracker.slnx
  dotnet build SavingsTracker.slnx --no-restore
else
  echo "[post-create] Skipping solution build (SavingsTracker.slnx not found yet)."
fi

echo "[post-create] Done."
