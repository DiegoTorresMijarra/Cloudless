#!/usr/bin/env bash
# Rehearsal of the signing of a release (issue 0209), for the CI and for local checks: renames the test builds as release
# packages, generates a DISPOSABLE encrypted key, writes the manifest, signs and verifies. The private key is never printed
# nor left behind. OUTPUT gets packages/ and key.pub (marked TEST ONLY, so no release can use it).
#
#   scripts/agent-release-rehearsal.sh <version> <test-builds-dir> <output-dir>
set -euo pipefail
version=${1:?usage: agent-release-rehearsal.sh <version> <test-builds-dir> <output-dir>}
input=${2:?test builds folder}
output=${3:?output folder}
release=$(dirname "$0")/agent-release.sh
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$output/packages"
for name in "devicecloud-agent-$version-x64.msi" "devicecloud-agent_${version}_amd64.deb" "devicecloud-agent-$version-linux-x64.tar.gz"; do
  case $name in
    *.msi) built=devicecloud-agent-$version-test-x64.msi ;;
    *.deb) built=${name%.deb}-test.deb ;;
    *) built=${name%.tar.gz}-test.tar.gz ;;
  esac
  cp "$input/$built" "$output/packages/$name"
  chmod 644 "$output/packages/$name"
done
password=$(head -c 24 /dev/urandom | base64 | tr -d '/+=')
printf '%s\n%s\n' "$password" "$password" | minisign -G -p "$work/key.pub" -s "$work/key.sec" >/dev/null 2>&1
{ echo 'untrusted comment: TEST ONLY - disposable key of a rehearsal'; tail -n 1 "$work/key.pub"; } > "$output/key.pub"
"$release" manifest --version "$version" --dir "$output/packages"
MINISIGN_SECRET_KEY_FILE=$work/key.sec MINISIGN_PASSWORD=$password \
  "$release" sign --version "$version" --dir "$output/packages" --public-key-file "$output/key.pub"
"$release" verify --version "$version" --dir "$output/packages" --public-key-file "$output/key.pub"
