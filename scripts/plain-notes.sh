#!/usr/bin/env bash
# Release notes without the changelog action: the commit titles from <from> to <to>, oldest first, without the
# housekeeping commits and without the "type(modules): " prefix. The workflows use it when the action fails.
#
# Usage: ./scripts/plain-notes.sh <from> <to>
set -euo pipefail

FROM="${1:?Usage: ./scripts/plain-notes.sh <from> <to>}"
TO="${2:?Usage: ./scripts/plain-notes.sh <from> <to>}"

git log --no-merges --reverse --pretty='%s' "$FROM..$TO" \
  | { grep -vE '^(\[skip ci\] )?(build|chore|ci|docs|refactor|revert|style|test)(\([^)]*\))?!?: ' || true; } \
  | sed -E 's/^(\[skip ci\] )?(feat|fix|perf)(\([^)]*\))?!?: //; s/^/- /'
