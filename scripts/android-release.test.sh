#!/usr/bin/env bash
# Tests of scripts/android-release.sh (issue 0252). Needs the Android SDK (ANDROID_HOME, build-tools 36.0.0 and
# android-36), keytool and jq. Every keystore is made here and thrown away.
set -u
here=$(cd "$(dirname "$0")" && pwd)
script=$here/android-release.sh
[ -n "${ANDROID_HOME:-}" ] || { echo "ANDROID_HOME is needed" >&2; exit 2; }
command -v keytool >/dev/null || { echo "keytool is needed" >&2; exit 2; }
command -v jq >/dev/null || { echo "jq is needed" >&2; exit 2; }
tools=$ANDROID_HOME/build-tools/36.0.0
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failures=0

check() { local what=$1; shift; if "$@" >"$work/out" 2>&1; then echo "ok   $what"; else echo "FAIL $what"; sed 's/^/     /' "$work/out" | head -5; failures=$((failures + 1)); fi; }
# The command has to fail AND say why.
refused() { # description, expected message, command...
  local what=$1 message=$2
  shift 2
  if "$@" >"$work/out" 2>&1; then echo "FAIL $what (accepted)"; failures=$((failures + 1))
  elif grep -qF -- "$message" "$work/out"; then echo "ok   $what"
  else echo "FAIL $what (no '$message')"; sed 's/^/     /' "$work/out" | head -5; failures=$((failures + 1)); fi
}
# The command succeeds AND says something.
says() { # description, expected text, command...
  local what=$1 text=$2
  shift 2
  if "$@" >"$work/out" 2>&1 && grep -qF -- "$text" "$work/out"; then echo "ok   $what"
  else echo "FAIL $what (no '$text')"; sed 's/^/     /' "$work/out" | head -5; failures=$((failures + 1)); fi
}

echo "# versionCode"
code() { "$script" version-code "$1"; }
is_code() { test "$(code "$1" 2>/dev/null)" = "$2"; }
check "1.2.3 is 10203" is_code 1.2.3 10203
check "12.99.99 is 129999" is_code 12.99.99 129999
check "leading zeros are not octal" is_code 1.08.09 10809
check "a prerelease has the code of its version" is_code 0.0.1-rc.1 1
refused "minor over 99" "minor" code 1.100.0
refused "patch over 99" "patch" code 1.0.100
refused "0.0.0 has no valid versionCode" "versionCode" code 0.0.0
refused "not a version" "X.Y.Z" code 1.2

echo "# the version grows"
grows() { # version, published tags...
  local version=$1
  shift
  printf '%s\n' "$@" | "$script" check-version "$version"
}
check "the first release" grows 1.0.0 ""
check "a higher version" grows 1.2.0 v1.1.9 v1.0.0 v0.9.0-rc.1
refused "a lower version" "versionCode no creciente" grows 1.1.0 v1.0.0 v1.2.0
says "a prerelease and its version share the code, with a warning" "mismo versionCode" grows 1.2.0 v1.2.0-rc.1 v1.1.0
says "two prereleases share the code, with a warning" "mismo versionCode" grows 1.2.0-rc.2 v1.2.0-rc.1
refused "a prerelease after its version" "versionCode no creciente" grows 1.2.0-rc.3 v1.2.0
check "running the same tag again is not a conflict" grows 1.2.0 v1.2.0 v1.1.0
check "other tags are ignored" grows 1.2.0 nightly v2 v1.100.0

echo "# signing"
export PASSWORD="throwaway-$RANDOM$RANDOM"
keystore() { # file, alias
  keytool -genkeypair -keystore "$1" -storetype PKCS12 -storepass:env PASSWORD -alias "$2" -keyalg RSA -keysize 2048 \
    -validity 30 -dname "CN=Device Cloud TEST ONLY" >/dev/null 2>&1
}
fingerprint_of() { keytool -list -v -keystore "$1" -storepass:env PASSWORD 2>/dev/null | sed -n 's/^[[:space:]]*SHA256: //p' | head -n 1; }
keystore "$work/release.p12" release
keystore "$work/other.p12" other
cp "$work/release.p12" "$work/two.p12"
keystore "$work/two.p12" second
fingerprint=$(fingerprint_of "$work/release.p12")
printf '# TEST ONLY\n%s\n' "$fingerprint" > "$work/cert.sha256"
printf '# PROVISIONAL - no release certificate yet\n' > "$work/provisional.sha256"
printf '# TEST ONLY\n%s\n' "$(fingerprint_of "$work/other.p12")" > "$work/other.sha256"
"$here/android-test-apk.sh" "$work/unsigned.apk" 1.5.0 10500
"$here/android-test-apk.sh" "$work/debuggable.apk" 1.5.0 10500 --debuggable
"$here/android-test-apk.sh" "$work/test-ca.apk" 1.5.0 10500 --test-ca
"$here/android-test-apk.sh" "$work/foreign.apk" 1.5.0 10500 --package app.devicecloud.other
"$here/android-test-apk.sh" "$work/old-code.apk" 1.5.0 1

check "the fingerprint of the file is read" test "$("$script" certificate "$work/cert.sha256" 2>/dev/null)" = "$fingerprint"
check "the provisional file has no fingerprint" test -z "$("$script" certificate "$work/provisional.sha256" 2>&1)"
check "a fingerprint without colons is the same" sh -c "tr -d ':' < '$work/cert.sha256' | tr 'A-F' 'a-f' > '$work/plain.sha256' && test \"\$('$script' certificate '$work/plain.sha256')\" = '$fingerprint'"

mkdir "$work/tmp"
sign() { # apk, out, keystore, cert file [, password]
  TMPDIR=$work/tmp ANDROID_KEYSTORE_BASE64=$(base64 < "$3") ANDROID_KEYSTORE_PASSWORD=${5:-$PASSWORD} \
    "$script" sign --apk "$1" --out "$2" --cert-file "$4"
}
verify() { "$script" verify --apk "$1" --version "${3:-1.5.0}" --cert-file "${2:-$work/cert.sha256}"; }
check "the APK is signed" sign "$work/unsigned.apk" "$work/signed.apk" "$work/release.p12" "$work/cert.sha256"
cp "$work/out" "$work/sign.log"
refute_in() { ! grep -qF -- "$1" "$2"; }
check "the password is not printed" refute_in "$PASSWORD" "$work/sign.log"
check "no copy of the keystore is left" test -z "$(ls -A "$work/tmp")"
check "the signed APK verifies" verify "$work/signed.apk"
schemes() { "$tools/apksigner" verify --min-sdk-version 24 -v "$work/signed.apk" > "$work/schemes" && grep -q 'v1 scheme.*: false' "$work/schemes" &&
  grep -q 'v2 scheme.*: true' "$work/schemes" && grep -q 'v3 scheme.*: true' "$work/schemes"; }
check "it has the v2 and v3 schemes and not v1" schemes
check "it is aligned" "$tools/zipalign" -c -P 16 4 "$work/signed.apk"

refused "no keystore secret" "ANDROID_KEYSTORE_BASE64" env -u ANDROID_KEYSTORE_BASE64 ANDROID_KEYSTORE_PASSWORD=x \
  "$script" sign --apk "$work/unsigned.apk" --out "$work/no.apk" --cert-file "$work/cert.sha256"
refused "no password secret" "ANDROID_KEYSTORE_PASSWORD" env -u ANDROID_KEYSTORE_PASSWORD ANDROID_KEYSTORE_BASE64=eA== \
  "$script" sign --apk "$work/unsigned.apk" --out "$work/no.apk" --cert-file "$work/cert.sha256"
refused "a wrong password" "cannot sign" sign "$work/unsigned.apk" "$work/no.apk" "$work/release.p12" "$work/cert.sha256" wrong-password
refused "a keystore with two keys" "cannot sign" sign "$work/unsigned.apk" "$work/no.apk" "$work/two.p12" "$work/cert.sha256"
refused "another certificate than the documented one" "huella" sign "$work/unsigned.apk" "$work/no.apk" "$work/other.p12" "$work/cert.sha256"
refused "no documented fingerprint" "huella" sign "$work/unsigned.apk" "$work/no.apk" "$work/release.p12" "$work/provisional.sha256"
check "a refused signature leaves no APK" test ! -e "$work/no.apk"
check "nor a copy of the keystore" test -z "$(ls -A "$work/tmp")"

echo "# verification of what is published"
refused "an unsigned APK" "signature" verify "$work/unsigned.apk"
refused "a signed APK against another fingerprint" "huella" verify "$work/signed.apk" "$work/other.sha256"
"$tools/apksigner" sign --ks "$work/release.p12" --ks-pass env:PASSWORD --v1-signing-enabled false --v2-signing-enabled true \
  --v3-signing-enabled false --out "$work/v2-only.apk" "$work/unsigned.apk" >/dev/null 2>&1
refused "an APK without the v3 scheme" "v3" verify "$work/v2-only.apk"
signed() { sign "$work/$1.apk" "$work/$1-signed.apk" "$work/release.p12" "$work/cert.sha256" >/dev/null 2>&1; }
for f in debuggable test-ca foreign old-code; do signed "$f"; done
refused "a debuggable APK" "debuggable" verify "$work/debuggable-signed.apk"
refused "the certificate authority of the tests" "test CA" verify "$work/test-ca-signed.apk"
refused "another applicationId" "applicationId" verify "$work/foreign-signed.apk"
refused "a versionCode that is not the one of the version" "versionCode" verify "$work/old-code-signed.apk"
refused "another versionName" "versionName" verify "$work/signed.apk" "$work/cert.sha256" 1.5.0-rc.1

echo "# what the manifest says of the APK"
# shellcheck disable=SC2016 # jq variables, not shell ones
info_is() { "$script" info --apk "$work/signed.apk" > "$work/info.json" && jq -e --arg f "$fingerprint" \
  '. == {androidVersionCode: 10500, androidMinSdk: 29, signingCertificateSha256: $f}' "$work/info.json"; }
check "versionCode, minSdk and certificate of the APK" info_is

echo "$failures failures"
[ "$failures" = 0 ]
