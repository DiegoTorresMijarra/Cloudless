#!/usr/bin/env bash
# Checks the debug APK against issue 0224: minSdk 29, targetSdk 36 and no classes of the org.json artifact (U4).
set -euo pipefail

apk="${1:-$(dirname "$0")/app/build/outputs/apk/debug/app-debug.apk}"
build_tools="${ANDROID_HOME:?ANDROID_HOME is not set}/build-tools/36.0.0"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

"$build_tools/aapt2" dump badging "$apk" > "$work/badging"
"$build_tools/dexdump" "$apk" > "$work/dex"

fail() { echo "verify-apk: $1" >&2; exit 1; }
grep -qx "package: name='app.devicecloud.android' .*" "$work/badging" || fail "unexpected applicationId"
grep -qx "\(sdkVersion\|minSdkVersion\):'29'" "$work/badging" || fail "minSdk is not 29"
grep -qx "targetSdkVersion:'36'" "$work/badging" || fail "targetSdk is not 36"
grep -q "Class descriptor  : 'Lapp/devicecloud/android/MainActivity;'" "$work/dex" || fail "dex dump has no MainActivity"
if grep -q "Class descriptor  : 'Lorg/json/" "$work/dex"; then fail "the APK packages org.json classes"; fi
echo "verify-apk: ok"
