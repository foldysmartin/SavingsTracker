#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")"

command -v plantuml >/dev/null 2>&1 || {
  echo "[render] plantuml not found. Rebuild the dev container." >&2
  exit 1
}

mkdir -p svg
shopt -s nullglob
sources=(flows/*.puml)

if [ ${#sources[@]} -eq 0 ]; then
  echo "[render] No flow diagrams under flows/." >&2
  exit 1
fi

plantuml -charset UTF-8 -tsvg -Playout=smetana -o "$PWD/svg" "${sources[@]}"

echo "[render] Rendered ${#sources[@]} flow diagram(s) into svg/."
