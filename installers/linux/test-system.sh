#!/bin/bash
# The .deb and install.sh on a real system with systemd of user, in a container (issue 0208). The server is a stand-in.
#   installers/linux/test-system.sh <publish folder of linux-x64>
set -u
here=$(cd "$(dirname "$0")" && pwd)
publish=${1:?usage: test-system.sh <publish folder of linux-x64>}
image=devicecloud-agent-system-test
name=$image-$$
work=$(mktemp -d)
failures=0
trap 'docker rm -f "$name" >/dev/null 2>&1; rm -rf "$work"' EXIT

check() { # description, command...
  local what=$1
  shift
  if "$@" >"$work/last.log" 2>&1; then echo "ok   $what"; else
    echo "FAIL $what"
    sed 's/^/     /' "$work/last.log" | tail -n 15
    failures=$((failures + 1))
  fi
}
die() { echo "FAIL $*"; exit 1; }

# Disposable key: a test build could not be upgraded.
minisign -G -W -p "$work/key.pub" -s "$work/key.sec" >/dev/null || die "minisign"
for v in 1.5.0 1.5.1; do
  "$here/build-packages.sh" --version "$v" --publish-dir "$publish" --public-key "$(tail -n 1 "$work/key.pub")" \
    --output "$work/dist" >"$work/build.log" 2>&1 || die "build of $v: $(tail -n 3 "$work/build.log")"
done
minisign -S -s "$work/key.sec" -m "$work/dist/devicecloud-agent-1.5.1-linux-x64.tar.gz" >/dev/null || die "signature"
chmod -R a+rX "$work"

docker build -q -t "$image" "$here/system-test" >"$work/image.log" 2>&1 || die "image: $(tail -n 20 "$work/image.log")"
# Not --privileged: SYS_ADMIN to mount, and no seccomp or AppArmor profile (they forbid what systemd does at boot).
# Its own cgroup namespace, no device of the host and nothing of the host mounted.
docker run -d --name "$name" --cgroupns=private --cap-add SYS_ADMIN --security-opt seccomp=unconfined \
  --security-opt apparmor=unconfined --tmpfs /run --tmpfs /run/lock --network none "$image" >/dev/null || die "container"
docker cp "$work/dist/." "$name:/dist" >/dev/null || die "copy of the packages"
docker cp "$here/system-test/fake-server.py" "$name:/fake-server.py" >/dev/null || die "copy of the server"
root() { docker exec "$name" "$@"; }
as() { # user, shell command
  local user=$1 uid
  uid=$(root id -u "$user")
  docker exec -i -u "$user" -w "/home/$user" -e "HOME=/home/$user" -e "XDG_RUNTIME_DIR=/run/user/$uid" \
    -e "DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/$uid/bus" "$name" sh -c "$2"
}
wait_for() { for _ in $(seq 60); do "$@" >/dev/null 2>&1 && return 0; sleep 0.5; done; return 1; }

wait_for root systemctl is-system-running --wait || root systemctl is-system-running
root systemd-run --quiet --unit=fake-server python3 /fake-server.py 8099 /tmp/unlinked || die "fake server"
for user in lucia pedro; do
  root loginctl enable-linger "$user" || die "linger"
  wait_for as "$user" 'systemctl --user show --property=Version' || die "no systemd of user for $user: $(root journalctl -n 20 --no-pager)"
done

server=http://127.0.0.1:8099
credential=.config/devicecloud-agent/credential.json
unit=devicecloud-agent.service
active="systemctl --user is-active --quiet $unit"
running_from() { # user, folder: the main process of the unit is the installed binary
  as "$1" "readlink /proc/\$(systemctl --user show -p MainPID --value $unit)/exe | grep -q '^$2'"
}

echo "# .deb"
check "the .deb installs" root dpkg -i /dist/devicecloud-agent_1.5.0_amd64.deb
check "it starts nothing for anybody" as lucia "! $active"
check "link against the server" as lucia "echo ABCD-1234 | devicecloud-agent link $server"
check "startup enable" as lucia "devicecloud-agent startup enable"
check "the unit is enabled for that user" as lucia "systemctl --user is-enabled --quiet $unit"
check "and for nobody else" as pedro "! systemctl --user is-enabled --quiet $unit"
check "the unit starts" as lucia "systemctl --user start $unit"
check "the process of the unit is the one of /opt" running_from lucia /opt/devicecloud-agent/
check "stop" as lucia "devicecloud-agent stop"
check "a stopped agent is not restarted" wait_for as lucia "! $active"
as lucia "systemctl --user start $unit"
before=$(as lucia "sha256sum $credential")
check "the .deb upgrades" root dpkg -i /dist/devicecloud-agent_1.5.1_amd64.deb
check "the agent restarts after the upgrade" as lucia "systemctl --user restart $unit && $active"
check "the credential is kept (same device)" as lucia "grep -q 11111111-2222-3333-4444-555555555555 $credential"
check "there was a credential before the upgrade" test -n "$before"
check "unlink" as lucia "devicecloud-agent unlink --disable-startup"
check "the server was told" root grep -q unlink /tmp/unlinked
check "the credential is gone" as lucia "test ! -e $credential"
check "the unit is not enabled any more" as lucia "! systemctl --user is-enabled --quiet $unit"
check "the .deb is removed" root dpkg -r devicecloud-agent
check "no binary is left" root sh -c 'test ! -e /usr/bin/devicecloud-agent && test ! -e /opt/devicecloud-agent/devicecloud-agent'

echo "# tar.gz and install.sh"
root rm -f /tmp/unlinked
check "install.sh installs and links" as pedro "tar -xzf /dist/devicecloud-agent-1.5.0-linux-x64.tar.gz && echo ABCD-1234 | devicecloud-agent-1.5.0-linux-x64/install.sh --server $server"
installed=.local/share/devicecloud-agent/current
check "the unit is enabled" as pedro "systemctl --user is-enabled --quiet $unit"
check "the unit is active" as pedro "$active"
check "the process of the unit is the installed one" running_from pedro /home/pedro/.local/share/devicecloud-agent/releases/1.5.0-
check "there is a credential" as pedro "test -s $credential"
check "install.sh upgrades a signed package" as pedro "$installed/install.sh --upgrade /dist/devicecloud-agent-1.5.1-linux-x64.tar.gz"
check "the new release runs" running_from pedro /home/pedro/.local/share/devicecloud-agent/releases/1.5.1-
check "the credential is kept" as pedro "test -s $credential"
check "install.sh --uninstall --purge" as pedro "$installed/install.sh --uninstall --purge"
check "the server was told" root grep -q unlink /tmp/unlinked
check "the credential and the state are gone" as pedro "test ! -e $credential && test ! -e .local/state/devicecloud-agent/state.db"
check "the unit and the binaries are gone" as pedro "! $active && test ! -e .config/systemd/user/$unit && test ! -e $installed"

echo "failures: $failures"
[ "$failures" -eq 0 ]
