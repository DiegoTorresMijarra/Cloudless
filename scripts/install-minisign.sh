#!/usr/bin/env bash
# Installs the pinned minisign used to sign and verify the releases (issue 0209), checked by its SHA-256.
#   scripts/install-minisign.sh [DIR]     # default /usr/local/bin (with sudo if it is not writable)
set -euo pipefail
version=0.12
sha256=9a599b48ba6eb7b1e80f12f36b94ceca7c00b7a5173c95c3efc88d9822957e73
dir=${1:-/usr/local/bin}
[ "$(uname -m)" = x86_64 ] || { echo "install-minisign: only x86_64 is pinned" >&2; exit 1; }
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
curl -sSfL --retry 3 -o "$work/minisign.tar.gz" \
  "https://github.com/jedisct1/minisign/releases/download/$version/minisign-$version-linux.tar.gz"
echo "$sha256  $work/minisign.tar.gz" | sha256sum -c --strict --quiet
tar -xzf "$work/minisign.tar.gz" -C "$work" --warning=no-unknown-keyword minisign-linux/x86_64/minisign
if [ -w "$dir" ]; then sudo=(); else sudo=(sudo); fi
"${sudo[@]}" install -m 755 "$work/minisign-linux/x86_64/minisign" "$dir/minisign"
"$dir/minisign" -v
