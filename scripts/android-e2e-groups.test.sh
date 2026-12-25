#!/usr/bin/env bash
# Every group of the Android end-to-end suite runs somewhere in CI: a new tests/E2E/android/*.spec.ts has to be added to a
# shard of E2E_GROUPS (.github/workflows/ci.yml) and to the groups of a manual run.
set -euo pipefail

root="${1:-$(cd "$(dirname "$0")/.." && pwd)}"
workflow="$root/.github/workflows/ci.yml"

# The groups of the shards: the quoted words after the branch of API 29, which runs `all` (only the old WebView, run.sh).
line="$(grep -E '^ *E2E_GROUPS:' "$workflow")"
[[ "$line" == *"&& 'all' || ("* ]] || { echo "E2E_GROUPS of ci.yml has changed its shape: update this script" >&2; exit 1; }
sharded=" $(grep -oE "'[^']*'" <<< "${line#*"&& 'all' || ("}" | tr -d "'" | tr '\n' ' ')"
manual="$(sed -n '/^ *android_e2e_group:/,/options:/s/.*options: *\[\(.*\)\].*/\1/p' "$workflow")"
manual=" ${manual//,/ } "

failed=0
for spec in "$root"/tests/E2E/android/*.spec.ts; do
  group="$(basename "$spec" .spec.ts)"
  # run.sh picks it on its own for the image with an old WebView.
  [[ "$group" == webview-notice ]] && continue
  [[ "$sharded" == *" $group "* ]] || { echo "no shard of E2E_GROUPS runs the group '$group'" >&2; failed=1; }
  [[ "$manual" == *" $group "* ]] || { echo "the group '$group' cannot be chosen in a manual run" >&2; failed=1; }
done
exit "$failed"
