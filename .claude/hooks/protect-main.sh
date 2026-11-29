#!/usr/bin/env bash
# Blocks git commands that would write to main/master.
# Reads the PreToolUse hook payload on stdin and answers with a permission decision.
set -u

payload=$(cat)
command=$(printf '%s' "$payload" | jq -r '.tool_input.command // empty' 2>/dev/null)

if [ -z "$command" ]; then
  exit 0
fi

# Only inspect git invocations.
case "$command" in
  *git*) ;;
  *) exit 0 ;;
esac

# Which branch would a write land on? Honour -C <dir> / --git-dir style prefixes.
dir=""
case "$command" in
  git\ -C\ *) dir=$(printf '%s' "$command" | sed -n 's/^.*git -C \([^ ]*\).*$/\1/p') ;;
esac

current_branch() {
  if [ -n "$dir" ]; then
    git -C "$dir" branch --show-current 2>/dev/null
  else
    git branch --show-current 2>/dev/null
  fi
}

branch=$(current_branch)

is_protected_branch() {
  case "$1" in
    main|master) return 0 ;;
    *) return 1 ;;
  esac
}

# Writes: commit, merge, rebase, reset, cherry-pick, revert, tag -d? no.
is_write_command() {
  printf '%s' "$command" | grep -Eq '(^|[;&|]|&&|\|\|)[[:space:]]*git([[:space:]]+-[^[:space:]]+([[:space:]]+[^[:space:]-][^[:space:]]*)?)*[[:space:]]+(commit|merge|rebase|reset|cherry-pick|revert|push|am|apply|stash[[:space:]]+pop|stash[[:space:]]+drop)([[:space:]]|$)'
}

is_explicit_protected_target() {
  # e.g. git push origin main, git merge main, git rebase master, git reset main
  printf '%s' "$command" | grep -Eq '[[:space:]](main|master)([[:space:]]|$)'
}

if is_write_command; then
  if is_protected_branch "$branch"; then
    cat <<EOF
{"hookSpecificOutput":{"hookEventName":"PreToolUse","permissionDecision":"ask","permissionDecisionReason":"This git command would write to the protected branch '$branch'. Approve only a merge you have reviewed."}}
EOF
    exit 0
  fi
  if is_explicit_protected_target "$command"; then
    cat <<EOF
{"hookSpecificOutput":{"hookEventName":"PreToolUse","permissionDecision":"ask","permissionDecisionReason":"This git command names main/master as its target. Approve only a merge you have reviewed."}}
EOF
    exit 0
  fi
fi

exit 0
