#!/usr/bin/env bash
# Checks the debug APK against issue 0224: minSdk 29, targetSdk 36 and no classes of the org.json artifact (U4);
# it must also carry the cut point of the end-to-end tests (issue 0255).
# With --release, the APK a release signs (issue 0252): the same, its version, and nothing of debug builds.
#
#   verify-apk.sh [apk]
#   verify-apk.sh --release VERSION_NAME VERSION_CODE [apk]
set -euo pipefail

version_name="" version_code=""
default=debug/app-debug.apk
if [ "${1:-}" = --release ]; then
  version_name="${2:?version name}"
  version_code="${3:?version code}"
  shift 3
  default=release/app-release-unsigned.apk
fi
apk="${1:-$(dirname "$0")/app/build/outputs/apk/$default}"
build_tools="${ANDROID_HOME:?ANDROID_HOME is not set}/build-tools/36.0.0"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

"$build_tools/aapt2" dump badging "$apk" > "$work/badging"
"$build_tools/dexdump" "$apk" > "$work/dex"

fail() { echo "verify-apk: $1" >&2; exit 1; }
grep -qx "package: name='app.devicecloud.android' .*" "$work/badging" || fail "unexpected applicationId"
grep -qx "\(sdkVersion\|minSdkVersion\):'29'" "$work/badging" || fail "minSdk is not 29"
grep -qx "targetSdkVersion:'36'" "$work/badging" || fail "targetSdk is not 36"
grep -qx "uses-permission: name='android.permission.ACCESS_MEDIA_LOCATION'" "$work/badging" || fail "ACCESS_MEDIA_LOCATION is not declared"
grep -q "Class descriptor  : 'Lapp/devicecloud/android/MainActivity;'" "$work/dex" || fail "dex dump has no MainActivity"
for permission in FOREGROUND_SERVICE FOREGROUND_SERVICE_DATA_SYNC RUN_USER_INITIATED_JOBS REQUEST_IGNORE_BATTERY_OPTIMIZATIONS WAKE_LOCK; do
  grep -qx "uses-permission: name='android.permission.$permission'" "$work/badging" || fail "$permission is not declared"
done
"$build_tools/aapt2" dump xmltree --file AndroidManifest.xml "$apk" > "$work/manifest"
# foregroundServiceType="dataSync" is 0x1: the service of «copy now» and the one of a promoted work.
for service in app.devicecloud.backup.bridge.CopyNowService androidx.work.impl.foreground.SystemForegroundService; do
  awk -v name="$service" '
    /E: / { if (found && typed) ok = 1; found = 0; typed = 0 }
    index($0, ":name(") && index($0, "=\"" name "\"") { found = 1 }
    /:foregroundServiceType\(/ && /=(0x0*)?1$/ { typed = 1 }
    END { if (found && typed) ok = 1; exit !ok }
  ' "$work/manifest" || fail "$service is not a dataSync foreground service"
done
if grep -q "Class descriptor  : 'Lorg/json/" "$work/dex"; then fail "the APK packages org.json classes"; fi
# The cut point of issue 0255 (kill the process before saving a refresh) is only in debug builds. Looking for its
# marker in the debug APK too shows that the search would find it in the release one.
unzip -p "$apk" 'classes*.dex' > "$work/classes"
cut=absent
if grep -aq 'die-before-saving-refresh' "$work/classes"; then cut=present; fi
if [ -z "$version_name" ]; then
  [ "$cut" = present ] || fail "the debug APK lacks the refresh cut point the end-to-end tests use"
else
  [ "$cut" = absent ] || fail "the APK carries the refresh cut point of debug builds"
  grep -q "^package: .* versionCode='$version_code' versionName='$version_name' " "$work/badging" || fail "unexpected version"
  if grep -q '^application-debuggable' "$work/badging"; then fail "the APK is debuggable"; fi
  "$build_tools/aapt2" dump resources "$apk" > "$work/resources"
  if grep -q 'raw/devicecloud_test_ca' "$work/resources"; then fail "the APK carries the test CA"; fi
fi
echo "verify-apk: ok"
