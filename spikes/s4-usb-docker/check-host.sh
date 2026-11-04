#!/usr/bin/env bash
# S4 - step 1 (host): show how /media (or $1) is mounted and with which propagation.
# Docker's rslave only receives new mounts if the host mount point is "shared" (or the parent is).
set -euo pipefail
dir="${1:-/media}"
echo "== findmnt for $dir (and its parents)"
findmnt -o TARGET,PROPAGATION,FSTYPE,SOURCE --target "$dir" || true
echo
echo "== root propagation"
findmnt -o TARGET,PROPAGATION /
echo
echo "== block devices"
lsblk -o NAME,FSTYPE,SIZE,MOUNTPOINTS 2>/dev/null || true
echo
echo "== docker"
docker version --format 'client {{.Client.Version}} / server {{.Server.Version}}'
docker info --format 'rootless={{.SecurityOptions}}' 2>/dev/null || true
