#!/usr/bin/env bash
# Token metrics of a PM session and its subagents, read from Claude Code's local transcripts.
# Usage: bash .claude/skills/pm/metrics.sh [session-transcript.jsonl]
# Without an argument it takes the most recent session transcript of this project.
# Prints one line per agent and a summary: turns, input processed (cache reads + writes + new input),
# average and maximum context per turn, and output. Requires jq.
set -euo pipefail

project_dir="$HOME/.claude/projects/$(pwd | sed 's|[/.]|-|g')"
session="${1:-$(ls -t "$project_dir"/*.jsonl 2>/dev/null | head -1)}"
[ -f "$session" ] || { echo "No session transcript found in $project_dir" >&2; exit 1; }
subagents="${session%.jsonl}/subagents"

usage() { # file -> "turns input output maxctx" (assistant messages deduplicated by id)
  jq -r 'select(.message.usage) | [.message.id,
      ((.message.usage.input_tokens//0)+(.message.usage.cache_creation_input_tokens//0)+(.message.usage.cache_read_input_tokens//0)),
      (.message.usage.output_tokens//0)] | @tsv' "$1" 2>/dev/null |
    sort -u -k1,1 | awk -F'\t' '{n++; i+=$2; o+=$3; if ($2>m) m=$2} END {printf "%d %d %d %d\n", n, i, o, m}'
}

printf '%-28s %-14s %6s %10s %9s %9s %9s\n' agent type turns in_Mtok avg_k max_k out_Mtok
total_in=0; total_out=0; workers_in=0; workers_turns=0
row() { # name type turns in out max
  local avg=0; [ "$3" -gt 0 ] && avg=$(( $4 / $3 / 1000 ))
  awk -v n="$1" -v t="$2" -v tu="$3" -v i="$4" -v o="$5" -v m="$6" -v a="$avg" \
    'BEGIN {printf "%-28s %-14s %6d %10.1f %9d %9d %9.2f\n", n, t, tu, i/1e6, a, m/1000, o/1e6}'
}
read -r t i o m < <(usage "$session")
row "PM" "main" "$t" "$i" "$o" "$m"; total_in=$((total_in+i)); total_out=$((total_out+o))
pm_in=$i
if [ -d "$subagents" ]; then
  for f in "$subagents"/*.jsonl; do
    meta="${f%.jsonl}.meta.json"
    type=$(jq -r '.agentType // "?"' "$meta" 2>/dev/null || echo "?")
    desc=$(jq -r '.description // ""' "$meta" 2>/dev/null | cut -c1-28)
    read -r t i o m < <(usage "$f")
    row "$desc" "$type" "$t" "$i" "$o" "$m"
    total_in=$((total_in+i)); total_out=$((total_out+o))
    case "$type" in impl-*) workers_in=$((workers_in+i)); workers_turns=$((workers_turns+t));; esac
  done
fi
awk -v ti="$total_in" -v to="$total_out" -v wi="$workers_in" -v wt="$workers_turns" -v pi="$pm_in" 'BEGIN {
  printf "\nTotal input %.1f M, output %.2f M. Workers %.1f M (%.0f%%, avg context %.0f k). PM %.1f M (%.0f%%).\n",
    ti/1e6, to/1e6, wi/1e6, (ti?100*wi/ti:0), (wt?wi/wt/1000:0), pi/1e6, (ti?100*pi/ti:0) }'
