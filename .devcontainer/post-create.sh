#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/.."

if [ -n "${GH_TOKEN:-}" ]; then
  echo "[post-create] Signing git in as the bot..."
  gh auth setup-git
  git config --global user.name "$STACKED_PR_BOT_LOGIN"
  git config --global user.email "$(gh api user --jq '"\(.id)+\(.login)@users.noreply.github.com"')"
else
  echo "[post-create] STACKED_PR_BOT_TOKEN is not set on the host; git cannot push."
fi

if [ -f SavingsTracker.slnx ]; then
  echo "[post-create] Restoring and building solution..."
  dotnet restore SavingsTracker.slnx
  dotnet build SavingsTracker.slnx --no-restore
else
  echo "[post-create] Skipping solution build (SavingsTracker.slnx not found yet)."
fi

echo "[post-create] Done."
