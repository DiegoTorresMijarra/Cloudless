#!/usr/bin/env bash
# Tests for validate-release-tag.sh (issue 0013, scenario "tag mal formado"). Run: scripts/validate-release-tag.test.sh
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
failures=0

expect_ok() { # tag, expected version, expected prerelease
  local out; out="$("$here/validate-release-tag.sh" "$1" 2>&1)" || { echo "FAIL: $1 rejected: $out"; failures=$((failures+1)); return; }
  if grep -qx "version=$2" <<<"$out" && grep -qx "prerelease=$3" <<<"$out"; then
    echo "ok: $1 accepted (version=$2 prerelease=$3)"
  else
    echo "FAIL: $1 -> $out"; failures=$((failures+1))
  fi
}
expect_bad() {
  if "$here/validate-release-tag.sh" "$1" >/dev/null 2>&1; then echo "FAIL: '$1' accepted"; failures=$((failures+1)); else echo "ok: '$1' rejected"; fi
}

expect_ok v0.1.0 0.1.0 false
expect_ok v1.20.3 1.20.3 false
expect_ok v0.2.0-rc.1 0.2.0-rc.1 true
expect_ok v1.0.0-beta 1.0.0-beta true
for bad in v1.2 1.2.3 v1.2.3.4 v01.2.3 v1.2.3- v1.2.3-rc..1 "v1.2.3 " vX.Y.Z "" latest v1.2.3+build; do expect_bad "$bad"; done

# A hyphen inside the pre-release would pass here and fail later in the package builds.
for bad in v1.0.0-rc-1 v1.0.0-rc.1-2; do expect_bad "$bad"; done
out="$("$here/validate-release-tag.sh" v1.0.0-rc-1 2>&1)"
if grep -qF 'v1.0.0-rc.1' <<<"$out"; then echo "ok: the message proposes rc.1"; else echo "FAIL: no proposal in: $out"; failures=$((failures+1)); fi

# The exit code of the validator is lost in "| tee" unless the step runs with pipefail ("shell: bash").
if awk '/^      - /{sh=0} /^        shell: bash$/{sh=1} /^        run: .*[^|]\|[^|]/ && !sh {bad=1; print} END{exit bad}' \
  "$here/../.github/workflows/release.yml"; then
  echo "ok: every one-line pipe of release.yml runs with pipefail"
else
  echo "FAIL: a pipe of release.yml without 'shell: bash'"; failures=$((failures+1))
fi

if [[ $failures -eq 0 ]]; then echo "all passed"; else echo "$failures failure(s)"; exit 1; fi
