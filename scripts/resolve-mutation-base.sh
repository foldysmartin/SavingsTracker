#!/usr/bin/env bash
# Prints the commit the mutation scripts compare against.
# Exit codes: 0 resolved, 1 the parent of a stacked pull request is unknown, 64 usage error.
set -euo pipefail

usage() {
  echo "Usage: scripts/resolve-mutation-base.sh <base-sha> [<stack-base-sha> <stack-position>]" >&2
  exit 64
}

if [ "$#" -ne 1 ] && [ "$#" -ne 3 ]; then
  usage
fi

base_sha="$1"
stack_base_sha="${2:-}"
stack_position="${3:-}"

if [ -z "$base_sha" ]; then
  usage
fi

# The workflow passes empty stack values for a pull request that is not part of a stack.
if [ -z "$stack_base_sha" ] && [ -z "$stack_position" ]; then
  echo "$base_sha"
  exit 0
fi

if [ -z "$stack_base_sha" ] || ! [[ "$stack_position" =~ ^[1-9][0-9]*$ ]]; then
  usage
fi

# Only the bottom pull request sits on the stack's own base. One above it that reports the same base
# would be compared against the wrong commit, and be judged on its parents' changes too.
if [ "$stack_position" -gt 1 ] && [ "$base_sha" = "$stack_base_sha" ]; then
  echo "[mutation] Pull request $stack_position of the stack reports the stack's base $base_sha instead of its parent." >&2
  exit 1
fi

echo "$base_sha"
