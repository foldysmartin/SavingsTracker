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

# FS3559 ("a type has been implicitly inferred as 'obj'") stays a warning in Mutato's build only.
# Mutato adds a generated file to each project it mutates, and that file raises FS3559, which the
# compiler policy turns into an error. Every other build still fails on it (docs/adr/0014).
# TODO: remove MSBuildWarningsNotAsErrors once a Mutato version generates code without FS3559.
#
# Mutato targets .NET 10, and only the .NET 11 runtime is installed, hence the roll-forward.
MSBuildWarningsNotAsErrors=FS3559 DOTNET_ROLL_FORWARD=Major dotnet mutato --plain --files "$(paste -sd, <<< "$changed")"
