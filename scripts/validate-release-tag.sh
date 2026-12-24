#!/usr/bin/env bash
# Validates a release tag (issue 0013). Accepts vX.Y.Z and vX.Y.Z-<prerelease> (semver identifiers).
# On success prints "version=X.Y.Z[-pre]" and "prerelease=true|false" (GITHUB_OUTPUT format) and exits 0.
# On failure prints a message to stderr and exits 1.
set -euo pipefail

tag="${1:-}"
num='(0|[1-9][0-9]*)'
# No hyphen inside an identifier: the package builds (build-msi.ps1, build-packages.sh) do not take it.
ident='[0-9A-Za-z]+'
regex="^v(${num}\\.${num}\\.${num})(-${ident}(\\.${ident})*)?\$"

if [[ ! "$tag" =~ $regex ]]; then
  echo "Invalid release tag '$tag': expected vX.Y.Z or vX.Y.Z-prerelease (for example v0.1.0 or v0.2.0-rc.1)" >&2
  if [[ "$tag" =~ ^v${num}\.${num}\.${num}-[0-9A-Za-z.]+- ]]; then
    base="${tag%%-*}" suffix="${tag#*-}"
    echo "A prerelease cannot contain hyphens: use dots, for example $base-${suffix//-/.}" >&2
  fi
  exit 1
fi

version="${tag#v}"
if [[ "$version" == *-* ]]; then prerelease=true; else prerelease=false; fi
echo "version=$version"
echo "prerelease=$prerelease"
