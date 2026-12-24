#!/usr/bin/env bash
# Builds the .deb and the tar.gz of the PC agent for linux-x64 (issues 0208 and 0209).
#
#   build-packages.sh --version X.Y.Z --output DIR (--public-key KEY | --test-build) [--publish-dir DIR]
#
# KEY is the minisign public key of the project (the base64 line of 56 characters); it may also come in the variable
# AgentSigningPublicKey. Without --publish-dir the script publishes the agent itself. The same publication, version and
# SOURCE_DATE_EPOCH give the same bytes.
set -euo pipefail
umask 022

die() { echo "build-packages: $*" >&2; exit 1; }

here=$(cd "$(dirname "$0")" && pwd)
repository=$(cd "$here/../.." && pwd)
version="" output="" publish="" key=${AgentSigningPublicKey:-} test_build=0
while [ $# -gt 0 ]; do
  case $1 in
    --version) version=${2:?}; shift 2 ;;
    --output) output=${2:?}; shift 2 ;;
    --publish-dir) publish=${2:?}; shift 2 ;;
    --public-key) key=${2:?}; shift 2 ;;
    --test-build) test_build=1; shift ;;
    *) die "unknown argument: $1" ;;
  esac
done

[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$ ]] || die "--version must be X.Y.Z or X.Y.Z-pre"
[ -n "$output" ] || die "--output is required"
suffix=""
if [ "$test_build" = 1 ]; then
  key="" suffix="-test"
else
  [ -n "$key" ] || die "--public-key is required (or --test-build, whose install.sh refuses to upgrade)"
  [[ $key =~ ^RW[A-Za-z0-9+/]{54}$ ]] || die "not a minisign public key"
fi

export SOURCE_DATE_EPOCH=${SOURCE_DATE_EPOCH:-$(git -C "$repository" log -1 --format=%ct)}
stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT

if [ -z "$publish" ]; then
  publish=$stage/publish
  dotnet publish "$repository/src/Agents/DeviceCloud.Agent.Pc/DeviceCloud.Agent.Pc.csproj" -c Release -r linux-x64 \
    --self-contained true -p:Version="$version" -p:AgentSigningPublicKey="$key" -o "$publish"
fi
[ -f "$publish/devicecloud-agent" ] || die "there is no devicecloud-agent in $publish"

# Fixed permissions, whatever the umask of the publication: nothing writable by group or others.
normalize() {
  find "$1" -type d -exec chmod 0755 {} +
  find "$1" -type f -exec chmod 0644 {} +
  for executable in "${@:2}"; do
    [ ! -f "$executable" ] || chmod 0755 "$executable"
  done
  find "$1" -exec touch -h -d "@$SOURCE_DATE_EPOCH" {} +
}

mkdir -p "$output"

# tar.gz
name=devicecloud-agent-$version-linux-x64
root=$stage/tar/$name
mkdir -p "$root/app"
cp -R "$publish/." "$root/app/"
cp "$here/devicecloud-agent.service" "$here/README.md" "$root/"
sed "s|@AGENT_SIGNING_PUBLIC_KEY@|$key|" "$here/install.sh" > "$root/install.sh"
echo "$version" > "$root/VERSION"
normalize "$root" "$root/install.sh" "$root/app/devicecloud-agent" "$root/app/createdump"
tar -C "$stage/tar" --format=gnu --sort=name --mtime="@$SOURCE_DATE_EPOCH" --owner=0 --group=0 --numeric-owner \
  -cf - "$name" | gzip -n -9 > "$output/$name$suffix.tar.gz"

# .deb
deb=$stage/deb
mkdir -p "$deb/DEBIAN" "$deb/opt/devicecloud-agent" "$deb/usr/bin" "$deb/usr/lib/systemd/user" \
  "$deb/usr/share/doc/devicecloud-agent"
cp -R "$publish/." "$deb/opt/devicecloud-agent/"
ln -s /opt/devicecloud-agent/devicecloud-agent "$deb/usr/bin/devicecloud-agent"
cp "$here/devicecloud-agent.service" "$deb/usr/lib/systemd/user/"
cp "$here/README.md" "$deb/usr/share/doc/devicecloud-agent/"
# A tilde sorts a pre-release before its release.
cat > "$deb/DEBIAN/control" <<CONTROL
Package: devicecloud-agent
Version: ${version/-/\~}
Architecture: amd64
Maintainer: Device Cloud <noreply@devicecloud.invalid>
Installed-Size: $(du -sk "$deb/opt" | cut -f1)
Depends: libc6, libgcc-s1, libstdc++6, libssl3 | libssl3t64, libicu78 | libicu76 | libicu74 | libicu72 | libicu70 | libicu67
Recommends: systemd, minisign
Section: utils
Priority: optional
Description: Device Cloud agent for Linux
 Scheduled backup of folders to a self-hosted Device Cloud server.${suffix:+
 .
 TEST BUILD: not signed with the key of the project.}
CONTROL
cat > "$deb/DEBIAN/postrm" <<'POSTRM'
#!/bin/sh
# The credential and the state of each user are theirs: removing the package leaves them alone.
exit 0
POSTRM
normalize "$deb" "$deb/DEBIAN/postrm" "$deb/opt/devicecloud-agent/devicecloud-agent" "$deb/opt/devicecloud-agent/createdump"
dpkg-deb --root-owner-group -Zxz --build "$deb" "$output/devicecloud-agent_${version}_amd64$suffix.deb" >/dev/null

ls "$output"
