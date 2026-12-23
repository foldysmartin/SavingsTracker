#!/usr/bin/env bash
# Fails when thresholds.break in .mutato/config.json is lower than on the base commit.
# Exit codes: 0 equal or higher, 1 lowered or unreadable, 64 usage error.
set -euo pipefail

if [ "$#" -ne 1 ]; then
  echo "Usage: scripts/check-mutation-ratchet.sh <base-ref>" >&2
  exit 64
fi

base_ref="$1"
config=".mutato/config.json"

cd "$(dirname "$0")/.."

fail() {
  echo "[mutation] $1" >&2
  exit 1
}

break_threshold() {
  jq -er '.thresholds.break | numbers'
}

git rev-parse --quiet --verify "$base_ref^{commit}" >/dev/null || fail "Unknown base commit: $base_ref"

head_threshold="$(break_threshold < "$config")" || fail "$config has no numeric thresholds.break."

if [ -z "$(git ls-tree --name-only "$base_ref" -- "$config")" ]; then
  echo "[mutation] $base_ref has no threshold yet; this change sets it to $head_threshold."
  exit 0
fi

base_threshold="$(git show "$base_ref:$config" | break_threshold)" \
  || fail "$config on $base_ref has no numeric thresholds.break."

if jq -en "$head_threshold < $base_threshold" >/dev/null; then
  fail "thresholds.break was lowered from $base_threshold to $head_threshold. It may only stay or rise."
fi

echo "[mutation] Threshold accepted: $base_threshold on the base, $head_threshold here."
