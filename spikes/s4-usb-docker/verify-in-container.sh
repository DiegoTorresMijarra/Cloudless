#!/usr/bin/env bash
# S4 - verify that a host directory bind-mounted with rslave shows mounts created AFTER the container started.
# The bind mount is read-write: per ADR-0019 the server writes the export to the disk.
# Usage: verify-in-container.sh [host_dir=/media] [seconds=120]
# Plug / unplug the USB disk (or run simulate-hotplug.sh) while this is running.
set -euo pipefail
dir="${1:-/media}"
secs="${2:-120}"
name="s4-probe-$$"
trap 'docker rm -f "$name" >/dev/null 2>&1 || true' EXIT

docker run -d --name "$name" \
  --mount "type=bind,source=$dir,target=/media,bind-propagation=rslave" \
  alpine:3 sleep "$((secs + 10))" >/dev/null
echo "container $name started with $dir -> /media (rslave); polling for $secs s"
prev=""
for _ in $(seq 1 "$secs"); do
  cur="$(docker exec "$name" sh -c 'cat /proc/self/mountinfo | grep " /media" | awk "{print \$5, \$9}" | sort' || true)"
  if [ "$cur" != "$prev" ]; then
    echo "--- $(date +%T) mounts under /media inside the container:"
    echo "${cur:-<none>}"
    docker exec "$name" ls -la /media || true
    prev="$cur"
  fi
  sleep 1
done
