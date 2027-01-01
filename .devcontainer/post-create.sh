#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/.."

# Docker creates the volume and the parent of the history mount as root.
sudo chown vscode:vscode /home/vscode/.claude /home/vscode/.claude/projects
git config --global credential.https://github.com.helper '!gh auth git-credential'

if [ -f SavingsTracker.slnx ]; then
  echo "[post-create] Restoring and building solution..."
  dotnet restore SavingsTracker.slnx
  dotnet build SavingsTracker.slnx --no-restore
else
  echo "[post-create] Skipping solution build (SavingsTracker.slnx not found yet)."
fi

echo "[post-create] Done."
