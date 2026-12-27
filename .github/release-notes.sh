#!/usr/bin/env bash
# Prints the part of CHANGELOG.md for one version, such as 0.1.1. Fails when there is none.
set -euo pipefail
notes=$(awk -v heading="## [$1]" '
  index($0, heading) == 1 { found = 1; next }
  /^## \[/ || /^\[[^]]+\]: / { found = 0 }
  found' "$(dirname "$0")/../CHANGELOG.md")
if [[ -z "${notes//[[:space:]]/}" ]]; then
  echo "CHANGELOG.md has no notes for $1" >&2
  exit 1
fi
printf '%s\n' "$notes"
