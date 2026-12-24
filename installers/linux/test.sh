#!/usr/bin/env bash
# Tests of the Linux packages and of install.sh (issue 0208). Needs dpkg-deb, minisign and GNU tar.
# Everything happens in a scratch folder with a fake application, systemctl and loginctl: nothing of the machine is touched.
# shellcheck disable=SC2016 # awk programs are quoted on purpose
set -u
here=$(cd "$(dirname "$0")" && pwd)
build=$here/build-packages.sh
command -v minisign >/dev/null || { echo "minisign is needed" >&2; exit 2; }
command -v dpkg-deb >/dev/null || { echo "dpkg-deb is needed" >&2; exit 2; }
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
export SOURCE_DATE_EPOCH=1700000000
failures=0

check() { # description, command...
  local what=$1
  shift
  if "$@" >/dev/null 2>&1; then echo "ok   $what"; else echo "FAIL $what"; failures=$((failures + 1)); fi
}
refute() { local what=$1; shift; check "$what" not "$@"; }
not() { ! "$@"; }

# Disposable keys, generated on every run.
minisign -G -W -p "$work/key.pub" -s "$work/key.sec" >/dev/null
minisign -G -W -p "$work/other.pub" -s "$work/other.sec" >/dev/null
key=$(tail -n 1 "$work/key.pub")
sign() { minisign -S -s "${2:-$work/key.sec}" -m "$1" >/dev/null; }

# The "published" application is a script that records how it was called.
publish() { # folder, version
  mkdir -p "$1"
  cat > "$1/devicecloud-agent" <<APP
#!/bin/sh
echo "app $2 \$*" >> "\$FAKE_LOG"
if [ "\$1" = link ]; then read -r code; echo "stdin \$code" >> "\$FAKE_LOG"; fi
[ "\$1" != unlink ] || [ -z "\${FAKE_UNLINK_FAILS:-}" ] || exit 2
APP
  echo data > "$1/DeviceCloud.Agent.Pc.Platform.Linux.dll"
  chmod 0775 "$1/devicecloud-agent" # build-packages.sh must not keep the group write bit
  chmod 0664 "$1/DeviceCloud.Agent.Pc.Platform.Linux.dll"
}
for v in 1.4.0 1.5.0; do
  publish "$work/publish-$v" "$v"
  "$build" --version "$v" --publish-dir "$work/publish-$v" --public-key "$key" --output "$work/dist" >/dev/null 2>"$work/build.log"
done
old=$work/dist/devicecloud-agent-1.4.0-linux-x64.tar.gz
new=$work/dist/devicecloud-agent-1.5.0-linux-x64.tar.gz
deb=$work/dist/devicecloud-agent_1.5.0_amd64.deb

echo "# packages"
check "both packages are built" test -f "$new" -a -f "$deb"
refute "a build without a key and without --test-build is refused" "$build" --version 1.0.0 --publish-dir "$work/publish-1.4.0" --output "$work/nokey"
refute "a malformed key is refused" "$build" --version 1.0.0 --publish-dir "$work/publish-1.4.0" --public-key "abc" --output "$work/badkey"
"$build" --version 1.5.0 --publish-dir "$work/publish-1.5.0" --public-key "$key" --output "$work/again" >/dev/null 2>&1
check "the tar.gz is reproducible" cmp "$new" "$work/again/${new##*/}"
check "the .deb is reproducible" cmp "$deb" "$work/again/${deb##*/}"
dpkg-deb -c "$deb" > "$work/deb.list" 2>/dev/null
dpkg-deb -e "$deb" "$work/control" 2>/dev/null
dpkg-deb -x "$deb" "$work/deb" 2>/dev/null
check "everything in the .deb belongs to root" awk 'BEGIN{n=0} $2!="root/root"{exit 1} {n++} END{exit n==0}' "$work/deb.list"
check "nothing in the .deb is writable by group or others" awk '$1!~/^l/ && (substr($1,6,1)=="w" || substr($1,9,1)=="w"){exit 1} END{exit NR==0}' "$work/deb.list"
check "the .deb installs the binary in /opt" test -x "$work/deb/opt/devicecloud-agent/devicecloud-agent"
check "the .deb links /usr/bin" grep -q ' ./usr/bin/devicecloud-agent -> /opt/devicecloud-agent/devicecloud-agent$' "$work/deb.list"
check "the .deb installs the user unit" cmp "$here/devicecloud-agent.service" "$work/deb/usr/lib/systemd/user/devicecloud-agent.service"
refute "the .deb enables the unit for nobody" grep -rE 'wants/|enable' "$work/deb.list" "$work/control"
check "the .deb is amd64" grep -qx 'Architecture: amd64' "$work/control/control"
check "the .deb maintainer is the project, not a machine address" grep -qx 'Maintainer: Device Cloud <noreply@devicecloud.invalid>' "$work/control/control"
check "postrm removes nothing" test -x "$work/control/postrm"
refute "no maintainer script touches home folders" grep -rE 'HOME|/home|rm ' "$work/control"

# The stubs of the machine.
mkdir -p "$work/stubs"
cat > "$work/stubs/systemctl" <<'STUB'
#!/bin/sh
echo "systemctl $*" >> "$FAKE_LOG"
[ -z "${FAKE_NO_SYSTEMD:-}" ] || exit 1
shift
case "$1" in
  is-active) test -f "$FAKE_ACTIVE" ;;
  start | restart) : > "$FAKE_ACTIVE" ;;
  enable) case "$*" in *--now*) : > "$FAKE_ACTIVE" ;; esac ;;
  stop) rm -f "$FAKE_ACTIVE" ;;
  disable) case "$*" in *--now*) rm -f "$FAKE_ACTIVE" ;; esac ;;
esac
STUB
cat > "$work/stubs/loginctl" <<'STUB'
#!/bin/sh
echo "loginctl $*" >> "$FAKE_LOG"
[ -z "${FAKE_NO_LINGER:-}" ] || exit 1
[ "$1" != show-user ] || echo Linger=yes
STUB
cat > "$work/stubs/id" <<'STUB'
#!/bin/sh
case "$1" in -u) echo "${FAKE_UID:-1000}" ;; -un) echo lucia ;; *) exit 1 ;; esac
STUB
chmod +x "$work"/stubs/*

fresh() { # a new user with an empty home; the path has spaces and a percent sign on purpose
  home="$work/home of lucia %h/$1"
  mkdir -p "$home" "$work/extract/$1"
  tar -xzf "$old" -C "$work/extract/$1" 2>/dev/null
  package=$work/extract/$1/devicecloud-agent-1.4.0-linux-x64
  export HOME="$home" FAKE_LOG="$home/calls.log" FAKE_ACTIVE="$home/active"
  unset XDG_DATA_HOME XDG_CONFIG_HOME XDG_STATE_HOME
  : > "$FAKE_LOG"
  root=$home/.local/share/devicecloud-agent
  unit=$home/.config/systemd/user/devicecloud-agent.service
  installed=$root/current/install.sh
}
run() { PATH="$work/stubs:$PATH" "$@" > "$home/out.log" 2>&1; }
said() { grep -q -- "$1" "$home/out.log"; }
called() { grep -q -- "$1" "$FAKE_LOG"; }
version() { cat "$root/current/VERSION" 2>/dev/null; }
leftovers() { find "$root" -maxdepth 1 -name 'tmp.*' 2>/dev/null | grep -q .; }

echo "# install"
fresh root
FAKE_UID=0 run "$package/install.sh"
check "as root it is refused" test $? -ne 0
refute "as root nothing is written" test -e "$root"

fresh plain
printf 'ABCD-1234\n' | run "$package/install.sh" --server https://cloud.casa
check "installs" test $? -eq 0
check "the version is in ~/.local/share" test "$(version)" = 1.4.0
check "the folder .local/bin links the current release" test -x "$home/.local/bin/devicecloud-agent" -a -L "$home/.local/bin/devicecloud-agent"
check "the install folder is private" test "$(stat -c %a "$root" 2>/dev/null)" = 700
check "the unit starts the current release" grep -qxF "ExecStart=:\"${root//%/%%}/current/devicecloud-agent\" run --background" "$unit"
check "the unit is enabled and started" called 'systemctl --user enable --now devicecloud-agent.service'
check "links with the url only" grep -qx 'app 1.4.0 link https://cloud.casa' "$FAKE_LOG"
check "the code goes through the standard input" grep -qx 'stdin ABCD-1234' "$FAKE_LOG"
check "linking happens before the agent starts" awk '/ link /{l=NR} /enable --now/{e=NR} END{exit !(l && e && l<e)}' "$FAKE_LOG"
if command -v systemd-analyze >/dev/null; then
  verify_unit() { test -f "$unit" && not grep -q devicecloud-agent.service <(SYSTEMD_LOG_LEVEL=warning systemd-analyze verify --man=no "$unit" 2>&1); }
  check "systemd-analyze accepts the unit" verify_unit
fi

fresh code
run "$package/install.sh" --code SECRET-CODE
check "there is no option for the code" test $? -ne 0
refute "a rejected argument is not echoed" said SECRET-CODE

fresh linger
run "$package/install.sh" --linger
check "--linger enables lingering" called 'loginctl enable-linger lucia'
fresh nolinger
FAKE_NO_LINGER=1 run "$package/install.sh" --linger
check "without permission to linger it warns and succeeds" test $? -eq 0
check "the warning names linger" said linger

fresh nosystemd
FAKE_NO_SYSTEMD=1 run "$package/install.sh"
check "without systemd of user it still installs" test $? -eq 0 -a "$(version)" = 1.4.0
check "without systemd of user it says how to start by hand" said 'devicecloud-agent run --background'
refute "without systemd of user there is no unit" test -e "$unit"

fresh reinstall-fails
run "$package/install.sh"
: > "$FAKE_LOG"
rm "$package/README.md" # the copy of the package fails half way
run "$package/install.sh"
check "a reinstall that fails to copy fails" test $? -ne 0
check "and leaves the installed release" test "$(version)" = 1.4.0
check "and the agent that was running is started again" test -f "$FAKE_ACTIVE"
check "after having stopped it" called ' stop '

fresh older-install
tar -xzf "$new" -C "$work/extract/older-install" 2>/dev/null
run "$work/extract/older-install/devicecloud-agent-1.5.0-linux-x64/install.sh"
: > "$FAKE_LOG"
run "$package/install.sh"
check "installing an older package over a newer one is refused" test $? -ne 0
check "and it says how to force it" said 'allow-downgrade'
check "and nothing changes" test "$(version)" = 1.5.0 -a -f "$FAKE_ACTIVE"
refute "and the agent is not stopped" called ' stop '
run "$package/install.sh" --allow-downgrade
check "--allow-downgrade installs the older one" test $? -eq 0 -a "$(version)" = 1.4.0

echo "# upgrade"
installed_user() {
  fresh "$1"
  run "$package/install.sh"
  mkdir -p "$home/.config/devicecloud-agent" "$home/.local/state/devicecloud-agent"
  echo secret > "$home/.config/devicecloud-agent/credential.json"
  echo state > "$home/.local/state/devicecloud-agent/state.db"
  : > "$FAKE_LOG"
}
untouched() { test "$(version)" = 1.4.0 && test -f "$FAKE_ACTIVE" && not leftovers && not called ' stop ' && test "$(find "$root/releases" -mindepth 1 -maxdepth 1 | wc -l)" = 1; }
refused() { # description, file, extra arguments...
  local what=$1 file=$2
  shift 2
  run "$installed" --upgrade "$file" "$@"
  check "$what is refused" test $? -ne 0
  check "$what leaves the installation as it was" untouched
}

installed_user upgrades
mkdir -p "$work/bad"
cp "$new" "$work/bad/tampered.tar.gz"
sign "$work/bad/tampered.tar.gz"
printf 'X' | dd of="$work/bad/tampered.tar.gz" bs=1 seek=100 conv=notrunc 2>/dev/null
refused "a package with a changed byte" "$work/bad/tampered.tar.gz"
check "it says the signature is not valid" said firma
cp "$new" "$work/bad/unsigned.tar.gz"
refused "a package without .minisig" "$work/bad/unsigned.tar.gz"
cp "$new" "$work/bad/foreign.tar.gz"
sign "$work/bad/foreign.tar.gz" "$work/other.sec"
refused "a package signed with another key" "$work/bad/foreign.tar.gz"

# A PATH with everything the script needs except minisign.
mkdir -p "$work/nominisign"
for tool in sh env cat cp mv rm ln mkdir rmdir mktemp tar gzip sed awk grep sort head tail dirname basename readlink chmod sync timeout flock find; do
  ln -sf "$(command -v "$tool")" "$work/nominisign/$tool"
done
sign "$new"
PATH="$work/stubs:$work/nominisign" "$installed" --upgrade "$new" > "$home/out.log" 2>&1
check "without minisign it is refused" test $? -ne 0
check "without minisign it says so" said minisign
check "without minisign nothing changes" untouched

# Validly signed, but with entries that must never be extracted.
hostile() { # name, tar arguments...
  local name=$1
  shift
  tar -czf "$work/bad/$name.tar.gz" "$@" 2>/dev/null
  sign "$work/bad/$name.tar.gz"
}
mkdir -p "$work/hostile/p/app"
echo 9.0.0 > "$work/hostile/p/VERSION"
cp "$work/publish-1.5.0/devicecloud-agent" "$work/hostile/p/app/"
ln -s /etc/passwd "$work/hostile/p/app/link"
hostile symlink -C "$work/hostile" p
rm "$work/hostile/p/app/link"
ln "$work/hostile/p/app/devicecloud-agent" "$work/hostile/p/app/hard"
hostile hardlink -C "$work/hostile" p
rm "$work/hostile/p/app/hard"
hostile parent -C "$work/hostile" --transform 's,^p/VERSION,p/../../escaped,' p
hostile absolute -P --transform "s,^$work/hostile/p/VERSION,$work/escaped," "$work/hostile/p"
for name in symlink hardlink parent absolute; do
  refused "a signed package with a $name entry" "$work/bad/$name.tar.gz"
done
refute "nothing was written outside" test -e "$work/escaped"

run "$installed" --upgrade "$new"
check "a signed upgrade succeeds" test $? -eq 0
check "the new version is installed" test "$(version)" = 1.5.0
check "the agent is stopped and started again" awk '/ stop /{s=NR} / start /{t=NR} END{exit !(s && t && s<t)}' "$FAKE_LOG"
check "the agent is running" test -f "$FAKE_ACTIVE"
check "the credential is kept" grep -qx secret "$home/.config/devicecloud-agent/credential.json"
check "the state is kept" grep -qx state "$home/.local/state/devicecloud-agent/state.db"
refute "no temporary files are left" leftovers

run "$installed" --upgrade "$old"
sign "$old"
run "$installed" --upgrade "$old"
check "an older version is refused" test $? -ne 0 -a "$(version)" = 1.5.0
run "$installed" --upgrade "$old" --allow-downgrade
check "--allow-downgrade installs it" test $? -eq 0 -a "$(version)" = 1.4.0

installed_user stopped
rm -f "$FAKE_ACTIVE"
run "$installed" --upgrade "$new"
check "an agent that was stopped is upgraded" test "$(version)" = 1.5.0
refute "and stays stopped" test -f "$FAKE_ACTIVE"

"$build" --version 1.4.0 --publish-dir "$work/publish-1.4.0" --test-build --output "$work/testbuild" >/dev/null 2>&1
fresh testbuild
tar -xzf "$work/testbuild/devicecloud-agent-1.4.0-linux-x64-test.tar.gz" -C "$work/extract/testbuild" 2>/dev/null
run "$package/install.sh"
check "a test build installs" test "$(version)" = 1.4.0
run "$installed" --upgrade "$new"
check "a test build refuses to upgrade" test $? -ne 0 -a "$(version)" = 1.4.0

echo "# uninstall"
installed_user uninstall
echo keep > "$root/not-ours"
run "$installed" --uninstall
check "uninstalls" test $? -eq 0
refute "the binaries are gone" test -e "$root/releases" -o -L "$root/current" -o -L "$home/.local/bin/devicecloud-agent"
refute "the unit is gone" test -e "$unit"
check "the unit was stopped and disabled" called 'disable --now'
check "the credential and the state are kept" test -f "$home/.config/devicecloud-agent/credential.json" -a -f "$home/.local/state/devicecloud-agent/state.db"
check "what the installer did not create is kept" test -f "$root/not-ours"
refute "without --purge the agent is not unlinked" called ' unlink$'
run "$package/install.sh" --purge
check "--purge without --uninstall is refused" test $? -ne 0

installed_user purge
run "$installed" --uninstall --purge
check "--uninstall --purge uninstalls" test $? -eq 0
check "it unlinks before it touches the unit" test "$(grep -nE ' unlink$|disable --now' "$FAKE_LOG" | head -n 1 | grep -c ' unlink$')" = 1
refute "and the binaries are gone" test -e "$root/releases" -o -L "$root/current"
check "it says the data was erased" said 'datos del agente se han borrado'

installed_user purge-offline
FAKE_UNLINK_FAILS=1 run "$installed" --uninstall --purge
check "if unlink fails, the uninstall fails" test $? -ne 0
check "nothing is uninstalled" test -x "$home/.local/bin/devicecloud-agent" -a -f "$unit"
check "the data is kept" test -f "$home/.config/devicecloud-agent/credential.json"
check "the agent that was running is started again" test -f "$FAKE_ACTIVE"
check "it says how to go on" said 'unlink --local-only'

echo "# tampered signature (issue 0215)"
installed_user badsig
mkdir -p "$work/bad"
cp "$new" "$work/bad/badsig.tar.gz"
sign "$work/bad/badsig.tar.gz"
# One character in the middle of the signature of the package (second line).
awk 'NR == 2 { c = substr($0, 40, 1); $0 = substr($0, 1, 39) (c == "A" ? "B" : "A") substr($0, 41) } { print }' \
  "$work/bad/badsig.tar.gz.minisig" > "$work/bad/altered" && mv "$work/bad/altered" "$work/bad/badsig.tar.gz.minisig"
refused "a package whose signature has a changed byte" "$work/bad/badsig.tar.gz"
check "it says the signature is not valid" said firma

# The real 'link', 'startup enable' and systemd of user are in test-system.sh.

echo "failures: $failures"
[ "$failures" -eq 0 ]
