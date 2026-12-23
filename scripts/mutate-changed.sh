#!/usr/bin/env bash
# Mutation-tests the library source files changed since the base commit.
# Exit codes: Mutato's own (0 passed, 1 no trustworthy result, 2 below thresholds.break), 64 usage error.
set -euo pipefail

if [ "$#" -ne 1 ]; then
  echo "Usage: scripts/mutate-changed.sh <base-ref>" >&2
  exit 64
fi

base_ref="$1"

cd "$(dirname "$0")/.."

# Deleted files are left out because Mutato stops on a path that matches no source file.
changed="$(git diff --name-only --diff-filter=d "$base_ref...HEAD" -- \
  ':(glob)src/SavingsTracker.*/**/*.fs' \
  ':(exclude)src/SavingsTracker.Web')"

if [ -z "$changed" ]; then
  echo "[mutation] No library source files changed; nothing to mutate."
  exit 0
fi

echo "[mutation] Changed library source files:"
echo "$changed"

dotnet tool restore

# Mutato targets .NET 10, and only the .NET 11 runtime is installed.
DOTNET_ROLL_FORWARD=Major dotnet mutato --plain --files "$(paste -sd, <<< "$changed")"
