#!/usr/bin/env bash
# S4 - cloud part: simulate a hot-plugged disk with a tmpfs mounted on a "shared" directory,
# without any real USB. Requires root on the Docker host.
# Usage: simulate-hotplug.sh [base=/mnt/s4-media]
# The bind mount is read-write: per ADR-0019 the server writes the export to the disk
# (DeviceCloud-Export/..., manifest.sqlite, .devicecloud/trash/).
# Exit code 0 = the mount appeared inside an rslave container started BEFORE the mount, the
# container could create, modify and delete a file that the host sees, and the mount disappeared
# after umount; 1 = propagation or write test failed; 2 = cannot mount in this environment.
set -euo pipefail
base="${1:-/mnt/s4-media}"
name="s4-sim-$$"
# ADR-0019 marker: DeviceCloud-Export/.devicecloud-target.json (holds the target id).
export_dir="DeviceCloud-Export"
marker_rel="$export_dir/.devicecloud-target.json"
marker_json='{"targetId":"s4-simulated-target"}'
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
  --mount "type=bind,source=$base,target=/media,bind-propagation=rslave" \
  alpine:3 sleep 120 >/dev/null

echo "before mount : $(docker exec "$name" ls /media | tr '\n' ' ')"
mount -t tmpfs -o size=4m tmpfs "$base/disk1"
mkdir -p "$base/disk1/$export_dir"
printf '%s\n' "$marker_json" > "$base/disk1/$marker_rel"
sleep 1
seen="$(docker exec "$name" cat "/media/disk1/$marker_rel" 2>/dev/null || true)"
echo "after mount  : marker='${seen:-<not visible>}'"

# Write test (read-write mount): create, modify and delete a file from the container,
# checking each step on the host.
host_file="$base/disk1/$export_dir/s4-write-test.txt"
ctr_file="/media/disk1/$export_dir/s4-write-test.txt"
write_ok=1
docker exec "$name" sh -c "echo created > '$ctr_file'" 2>/dev/null || write_ok=0
[ "$write_ok" = 1 ] && [ "$(cat "$host_file" 2>/dev/null)" = "created" ] || write_ok=0
docker exec "$name" sh -c "echo modified > '$ctr_file'" 2>/dev/null || write_ok=0
[ "$write_ok" = 1 ] && [ "$(cat "$host_file" 2>/dev/null)" = "modified" ] || write_ok=0
docker exec "$name" rm -f "$ctr_file" 2>/dev/null || write_ok=0
[ "$write_ok" = 1 ] && [ ! -e "$host_file" ] || write_ok=0
echo "write test   : $([ "$write_ok" = 1 ] && echo 'create/modify/delete visible on host' || echo FAILED)"

umount "$base/disk1"
sleep 1
gone="$(docker exec "$name" ls /media/disk1 2>/dev/null | wc -l)"
echo "after umount : entries visible=$gone"

if [ "$seen" = "$marker_json" ] && [ "$write_ok" = 1 ] && [ "$gone" = "0" ]; then
  echo "RESULT: rslave propagation and read-write access OK"; exit 0
fi
echo "RESULT: rslave propagation or read-write access FAILED"; exit 1
