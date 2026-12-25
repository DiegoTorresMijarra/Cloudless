#!/usr/bin/env bash
# The Android app in a release (issue 0252, backup.md 16.3): versionCode, signing with the release key, verification.
#
#   android-release.sh version-code X.Y.Z[-pre]
#   android-release.sh check-version X.Y.Z[-pre]          (the tags already published, one per line, on stdin)
#   android-release.sh certificate FILE                   (the documented SHA-256 of the signing certificate, if any)
#   android-release.sh sign   --apk UNSIGNED --out SIGNED --cert-file FILE
#   android-release.sh verify --apk SIGNED --version X.Y.Z[-pre] --cert-file FILE
#   android-release.sh info   --apk SIGNED                (the Android fields of the release manifest, as JSON)
#
# sign takes a PKCS12 keystore with ONE key from ANDROID_KEYSTORE_BASE64 (or the file ANDROID_KEYSTORE_FILE) and its
# password from ANDROID_KEYSTORE_PASSWORD. Neither goes in an argument nor in the output; the copy of the keystore is
# private (600) and always removed. verify and sign need build-tools 36.0.0 (ANDROID_HOME).
set -euo pipefail
umask 077

die() { echo "android-release: $*" >&2; exit 1; }

application_id=app.devicecloud.android
work=""
cleanup() { [ -z "$work" ] || rm -rf "$work"; }
trap cleanup EXIT

tool() {
  local path=${ANDROID_HOME:?ANDROID_HOME is not set}/build-tools/36.0.0/$1
  [ -x "$path" ] || die "$path is missing: install build-tools;36.0.0 with sdkmanager"
  printf '%s' "$path"
}

# major*10000 + minor*100 + patch. A prerelease has the code of its version.
version_code() {
  local major minor patch code
  [[ $1 =~ ^([0-9]{1,5})\.([0-9]{1,9})\.([0-9]{1,9})(-[0-9A-Za-z.]+)?$ ]] || die "the version must be X.Y.Z or X.Y.Z-pre, not '$1'"
  major=$((10#${BASH_REMATCH[1]})) minor=$((10#${BASH_REMATCH[2]})) patch=$((10#${BASH_REMATCH[3]}))
  [ "$minor" -le 99 ] || die "minor is $minor in $1: a versionCode only has room up to 99"
  [ "$patch" -le 99 ] || die "patch is $patch in $1: a versionCode only has room up to 99"
  code=$((major * 10000 + minor * 100 + patch))
  [ "$code" -gt 0 ] || die "version $1 gives versionCode 0, which Android does not accept"
  printf '%s\n' "$code"
}

# Android never installs a lower versionCode over a higher one: the tags already published decide.
check_version() {
  local version=$1 code tag published
  code=$(version_code "$version")
  while IFS= read -r tag || [ -n "$tag" ]; do
    [ "$tag" != "v$version" ] || continue
    # Tags that are not versions of this scheme were never an APK.
    published=$(version_code "${tag#v}" 2>/dev/null) || continue
    [[ $tag == v* ]] || continue
    if [ "$published" -gt "$code" ]; then
      die "versionCode no creciente: $version da $code y $tag ya publicada da $published"
    fi
    if [ "$published" -eq "$code" ]; then
      if [[ $version == *-* && $tag != *-* ]]; then
        die "versionCode no creciente: $version es una prerelease de $tag, que ya está publicada"
      fi
      echo "::warning::$version y $tag tienen el mismo versionCode ($code): Android no ofrece una como actualización de la otra."
    fi
  done
}

# Upper case with colons, as keytool prints it; nothing if it is not a SHA-256.
normalize() {
  local hex
  hex=$(printf '%s' "$1" | tr -d ': \r' | tr 'a-f' 'A-F')
  [[ $hex =~ ^[0-9A-F]{64}$ ]] || return 0
  printf '%s\n' "$hex" | sed 's/../&:/g; s/:$//'
}

certificate() {
  local line
  [ -f "$1" ] || return 0
  line=$(awk '!/^[[:space:]]*#/ && NF { print; exit }' "$1")
  normalize "$line"
}

expected_certificate() {
  local value
  value=$(certificate "$cert_file")
  [ -n "$value" ] || die "no hay huella del certificado de firma en $cert_file (docs/setup/release-signing.md)"
  printf '%s' "$value"
}

# The certificate, the schemes and the alignment of a signed APK.
check_signature() { # apk, expected fingerprint
  local report found
  # From API 24 so that v2 is checked too: for minSdk 29 alone, apksigner stops at v3.
  report=$("$(tool apksigner)" verify --min-sdk-version 24 --verbose --print-certs "$1" 2>/dev/null) ||
    die "$1 has no valid signature"
  grep -q '^Verified using v1 scheme.*: false$' <<< "$report" || die "$1 has a v1 (JAR) signature"
  grep -q '^Verified using v2 scheme.*: true$' <<< "$report" || die "$1 has no v2 signature"
  grep -q '^Verified using v3 scheme.*: true$' <<< "$report" || die "$1 has no v3 signature"
  grep -q '^Number of signers: 1$' <<< "$report" || die "$1 does not have exactly one signer"
  found=$(normalize "$(sed -n 's/^Signer #1 certificate SHA-256 digest: //p' <<< "$report")")
  [ "$found" = "$2" ] || die "la huella del certificado de $1 ($found) no es la documentada en $cert_file ($2)"
  "$(tool zipalign)" -c -P 16 4 "$1" >/dev/null || die "$1 is not aligned"
}

sign() {
  local expected keystore
  [ -f "$apk" ] || die "there is no APK in $apk"
  [ -n "${ANDROID_KEYSTORE_BASE64:-}${ANDROID_KEYSTORE_FILE:-}" ] || die "set ANDROID_KEYSTORE_BASE64 or ANDROID_KEYSTORE_FILE"
  [ -n "${ANDROID_KEYSTORE_PASSWORD:-}" ] || die "set ANDROID_KEYSTORE_PASSWORD"
  export ANDROID_KEYSTORE_PASSWORD
  expected=$(expected_certificate)
  work=$(mktemp -d)
  keystore=${ANDROID_KEYSTORE_FILE:-}
  if [ -z "$keystore" ]; then
    keystore=$work/keystore.p12
    printf '%s' "$ANDROID_KEYSTORE_BASE64" | base64 -d > "$keystore" 2>/dev/null || die "cannot sign: ANDROID_KEYSTORE_BASE64 is not base64"
  fi
  unset ANDROID_KEYSTORE_BASE64
  # zipalign goes first: it would break a signature made before it.
  "$(tool zipalign)" -f -P 16 4 "$apk" "$work/aligned.apk" >/dev/null || die "cannot align $apk"
  # No alias: the keystore has one key, and apksigner refuses it if it has more.
  "$(tool apksigner)" sign --ks "$keystore" --ks-type pkcs12 --ks-pass env:ANDROID_KEYSTORE_PASSWORD \
    --key-pass env:ANDROID_KEYSTORE_PASSWORD --v1-signing-enabled false --v2-signing-enabled true \
    --v3-signing-enabled true --v4-signing-enabled false --out "$work/signed.apk" "$work/aligned.apk" >"$work/apksigner.log" 2>&1 ||
    { grep -v '^Picked up' "$work/apksigner.log" >&2; die "cannot sign $apk (wrong password, damaged keystore or more than one key in it)"; }
  check_signature "$work/signed.apk" "$expected"
  chmod 644 "$work/signed.apk"
  mv "$work/signed.apk" "$out"
}

badging() { "$(tool aapt2)" dump badging "$apk" || die "cannot read $apk"; }
field() { sed -n "s/^package:.* $1='\([^']*\)'.*/\1/p" <<< "$2"; }

verify() {
  local expected code manifest resources
  [ -f "$apk" ] || die "there is no APK in $apk"
  code=$(version_code "$version")
  expected=$(expected_certificate)
  check_signature "$apk" "$expected"
  manifest=$(badging)
  [ "$(field name "$manifest")" = "$application_id" ] || die "the applicationId of $apk is not $application_id"
  [ "$(field versionCode "$manifest")" = "$code" ] || die "the versionCode of $apk is $(field versionCode "$manifest"), not $code"
  [ "$(field versionName "$manifest")" = "$version" ] || die "the versionName of $apk is not $version"
  ! grep -q '^application-debuggable' <<< "$manifest" || die "$apk is debuggable"
  resources=$("$(tool aapt2)" dump resources "$apk") || die "cannot read the resources of $apk"
  ! grep -q 'raw/devicecloud_test_ca' <<< "$resources" || die "$apk carries the test CA"
}

info() {
  local report fingerprint manifest code minimum
  [ -f "$apk" ] || die "there is no APK in $apk"
  report=$("$(tool apksigner)" verify --print-certs "$apk" 2>/dev/null) || die "$apk has no valid signature"
  fingerprint=$(normalize "$(sed -n 's/^Signer #1 certificate SHA-256 digest: //p' <<< "$report")")
  manifest=$(badging)
  code=$(field versionCode "$manifest")
  minimum=$(sed -n "s/^\(minSdkVersion\|sdkVersion\):'\([0-9]*\)'$/\2/p" <<< "$manifest" | head -n 1)
  jq -n --argjson code "$code" --argjson minimum "$minimum" --arg certificate "$fingerprint" \
    '{androidVersionCode: $code, androidMinSdk: $minimum, signingCertificateSha256: $certificate}'
}

command=${1:-}
[ $# -gt 0 ] && shift
case $command in
  version-code) version_code "${1:-}"; exit 0 ;;
  check-version) check_version "${1:-}"; exit 0 ;;
  certificate) certificate "${1:?}"; exit 0 ;;
esac

apk="" out="" cert_file="" version=""
while [ $# -gt 0 ]; do
  case $1 in
    --apk) apk=${2:?}; shift 2 ;;
    --out) out=${2:?}; shift 2 ;;
    --cert-file) cert_file=${2:?}; shift 2 ;;
    --version) version=${2:?}; shift 2 ;;
    *) die "unknown argument: $1" ;;
  esac
done

case $command in
  sign) [ -n "$apk" ] && [ -n "$out" ] && [ -n "$cert_file" ] || die "--apk, --out and --cert-file are required"; sign ;;
  verify) [ -n "$apk" ] && [ -n "$version" ] && [ -n "$cert_file" ] || die "--apk, --version and --cert-file are required"; verify ;;
  info) [ -n "$apk" ] || die "--apk is required"; info ;;
  *) die "unknown command: ${command:-(none)}" ;;
esac
