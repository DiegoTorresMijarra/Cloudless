#!/usr/bin/env bash
# S3 - provoke network cuts between the phone and the tus test server (server side, Docker).
# Usage: cut-network.sh <container> <network> [cycles=10] [down_s=20] [up_s=60]
# Disconnects the container from the Docker network for down_s seconds, reconnects, waits up_s, repeats.
# Logs every transition with a timestamp to cut-network.log (needed to correlate with the app's retries).
set -euo pipefail
c="$1"; net="$2"; cycles="${3:-10}"; down="${4:-20}"; up="${5:-60}"
log="cut-network.log"
for i in $(seq 1 "$cycles"); do
  echo "$(date -Is) cycle=$i DOWN ${down}s" | tee -a "$log"
  docker network disconnect "$net" "$c"
  sleep "$down"
  docker network connect "$net" "$c"
  echo "$(date -Is) cycle=$i UP   ${up}s" | tee -a "$log"
  sleep "$up"
done
