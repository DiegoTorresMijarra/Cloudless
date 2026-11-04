#!/usr/bin/env bash
# S4 - cloud part: simulate a hot-plugged disk with a tmpfs mounted on a "shared" directory,
# without any real USB. Requires root on the Docker host.
# Usage: simulate-hotplug.sh [base=/mnt/s4-media]
# Exit code 0 = the mount appeared inside an rslave container started BEFORE the mount, and it
# disappeared after umount; 1 = propagation did not work; 2 = cannot mount in this environment.
set -euo pipefail
base="${1:-/mnt/s4-media}"
name="s4-sim-$$"
cleanup() {
  docker rm -f "$name" >/dev/null 2>&1 || true
  umount "$base/disk1" 2>/dev/null || true
  umount "$base" 2>/dev/null || true
  rmdir "$base/disk1" "$base" 2>/dev/null || true
}
trap cleanup EXIT

mkdir -p "$base"
if ! mount --bind "$base" "$base" 2>/dev/null; then echo "cannot create bind mounts here (not root / no CAP_SYS_ADMIN)"; exit 2; fi
mount --make-shared "$base"
echo "host propagation of $base: $(findmnt -no PROPAGATION "$base")"

mkdir -p "$base/disk1"
docker run -d --name "$name" \
  --mount "type=bind,source=$base,target=/media,readonly,bind-propagation=rslave" \
  alpine:3 sleep 120 >/dev/null

echo "before mount : $(docker exec "$name" ls /media | tr '\n' ' ')"
mount -t tmpfs -o size=4m tmpfs "$base/disk1"
echo "SERVER-DISK-MARKER" > "$base/disk1/.devicecloud-disk"
sleep 1
seen="$(docker exec "$name" cat /media/disk1/.devicecloud-disk 2>/dev/null || true)"
echo "after mount  : marker='${seen:-<not visible>}'"
umount "$base/disk1"
sleep 1
gone="$(docker exec "$name" ls /media/disk1 2>/dev/null | wc -l)"
echo "after umount : entries visible=$gone"

if [ "$seen" = "SERVER-DISK-MARKER" ] && [ "$gone" = "0" ]; then echo "RESULT: rslave propagation OK"; exit 0; fi
echo "RESULT: rslave propagation FAILED"; exit 1
