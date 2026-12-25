#!/usr/bin/env bash
# A tiny unsigned APK with nothing but a manifest, to test the signing of releases (issue 0252) without a Gradle build.
#
#   scripts/android-test-apk.sh OUT VERSION_NAME VERSION_CODE [--debuggable] [--test-ca] [--package NAME]
set -euo pipefail
out=${1:?usage: android-test-apk.sh OUT VERSION_NAME VERSION_CODE [--debuggable] [--test-ca] [--package NAME]}
name=${2:?version name}
code=${3:?version code}
shift 3
debuggable=false test_ca=false package=app.devicecloud.android
while [ $# -gt 0 ]; do
  case $1 in
    --debuggable) debuggable=true; shift ;;
    --test-ca) test_ca=true; shift ;;
    --package) package=${2:?}; shift 2 ;;
    *) echo "android-test-apk: unknown argument: $1" >&2; exit 1 ;;
  esac
done
sdk=${ANDROID_HOME:?ANDROID_HOME is not set}
aapt2=$sdk/build-tools/36.0.0/aapt2
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cat > "$work/AndroidManifest.xml" <<XML
<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="$package">
    <application android:hasCode="false" android:debuggable="$debuggable" />
</manifest>
XML
resources=()
if [ "$test_ca" = true ]; then
  mkdir -p "$work/res/raw"
  echo 'not a certificate' > "$work/res/raw/devicecloud_test_ca.pem"
  "$aapt2" compile --dir "$work/res" -o "$work/res.zip"
  resources=("$work/res.zip")
fi
"$aapt2" link -o "$out" --manifest "$work/AndroidManifest.xml" -I "$sdk/platforms/android-36/android.jar" \
  --min-sdk-version 29 --target-sdk-version 36 --version-code "$code" --version-name "$name" "${resources[@]}"
