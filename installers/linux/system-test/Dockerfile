# A real Ubuntu with systemd for test-system.sh. The tag names the release; the packages come from its archive.
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-noble
RUN apt-get update -qq \
 && apt-get install -y -qq --no-install-recommends systemd systemd-sysv dbus dbus-user-session libpam-systemd minisign python3-minimal libpython3-stdlib >/dev/null \
 && rm -rf /var/lib/apt/lists/* \
 && useradd -m -u 1001 lucia && useradd -m -u 1002 pedro
STOPSIGNAL SIGRTMIN+3
# systemd needs to write in the cgroups of its own namespace, which Docker mounts read only.
CMD ["sh", "-c", "mount -o remount,rw /sys/fs/cgroup 2>/dev/null; exec /sbin/init"]
