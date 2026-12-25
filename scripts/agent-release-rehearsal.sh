#!/usr/bin/env bash
# Rehearsal of the signing of a release (issues 0209 and 0252), for the CI and for local checks: renames the test builds as
# release packages, generates a DISPOSABLE minisign key and a DISPOSABLE Android keystore, signs the unsigned release APK,
# writes the manifest, signs and verifies. No private key is printed nor left behind. OUTPUT gets packages/, key.pub and
# certificate.sha256 (both marked TEST ONLY, so no release can use them). The test builds include
# app-release-unsigned.apk, built with the same version. Needs ANDROID_HOME, keytool, minisign and jq.
#
#   scripts/agent-release-rehearsal.sh <version> <test-builds-dir> <output-dir>
set -euo pipefail
version=${1:?usage: agent-release-rehearsal.sh <version> <test-builds-dir> <output-dir>}
input=${2:?test builds folder}
output=${3:?output folder}
release=$(dirname "$0")/agent-release.sh
android=$(dirname "$0")/android-release.sh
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
ANDROID_KEYSTORE_PASSWORD=$(head -c 24 /dev/urandom | base64 | tr -d '/+=')
export ANDROID_KEYSTORE_PASSWORD
keytool -genkeypair -keystore "$work/android.p12" -storetype PKCS12 -storepass:env ANDROID_KEYSTORE_PASSWORD -alias rehearsal \
  -keyalg RSA -keysize 2048 -validity 2 -dname "CN=Device Cloud TEST ONLY" >/dev/null 2>&1
# The expected fingerprint comes from the keystore, never from the APK it has to check.
{
  echo '# TEST ONLY - disposable certificate of a rehearsal'
  keytool -list -v -keystore "$work/android.p12" -storepass:env ANDROID_KEYSTORE_PASSWORD 2>/dev/null |
    sed -n 's/^[[:space:]]*SHA256: //p' | head -n 1
} > "$output/certificate.sha256"
apk=$output/packages/devicecloud-android-$version.apk
ANDROID_KEYSTORE_FILE=$work/android.p12 "$android" sign --apk "$input/app-release-unsigned.apk" --out "$apk" \
  --cert-file "$output/certificate.sha256"
unset ANDROID_KEYSTORE_PASSWORD
"$android" verify --apk "$apk" --version "$version" --cert-file "$output/certificate.sha256"
"$android" info --apk "$apk" > "$work/apk-info.json"
"$release" manifest --version "$version" --dir "$output/packages" --apk-info "$work/apk-info.json"
MINISIGN_SECRET_KEY_FILE=$work/key.sec MINISIGN_PASSWORD=$password \
  "$release" sign --version "$version" --dir "$output/packages" --public-key-file "$output/key.pub"
"$release" verify --version "$version" --dir "$output/packages" --public-key-file "$output/key.pub"
