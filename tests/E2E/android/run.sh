#!/usr/bin/env bash
# End-to-end test of the Android app against the real server (issue 0254).
#   run.sh up              starts the stack (server, PostgreSQL, RustFS) with TLS on https://localhost:8443
#   run.sh test [group...] in a booted emulator (emulator-tests.sh): installs the app and runs a group, or all
#   run.sh down            removes the stack
# `up` and `test` need the debug build (./gradlew assembleDebug): the app and the certificates of its test authority.
# What a failure leaves, without tokens or passwords, is in tests/E2E/.android/artifacts.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
e2e="$(cd "$here/.." && pwd)"
android="$(cd "$e2e/../../src/Web/devicecloud-pwa/android" && pwd)"
apk="$android/app/build/outputs/apk/debug/app-debug.apk"
generated="$android/app/build/generated"
ca="$generated/res/generateTestAuthority/raw/devicecloud_test_ca.pem"
work="$e2e/.android"
artifacts="$work/artifacts"
port="${ANDROID_E2E_TLS_PORT:-8443}"

export E2E_PROJECT="${E2E_PROJECT:-devicecloud-e2e}"
export E2E_PUBLIC_URL="https://localhost:$port"
export E2E_SERVER_URL="$E2E_PUBLIC_URL"
export E2E_SERVER_CONTAINER="$E2E_PROJECT-devicecloud-server-1"
export E2E_COMPOSE_OVERLAY="$e2e/docker-compose.android.yml"
export ANDROID_E2E_TLS_PORT="$port"
export ANDROID_E2E_TLS_P12="$work/server.p12"
# The catalog of the app updates of this run: the group `update` rewrites it.
export ANDROID_E2E_PACKAGES="${ANDROID_E2E_PACKAGES:-$work/packages}"
export NODE_EXTRA_CA_CERTS="$ca"

# Installation codes, tokens, link codes and passwords do not leave the job.
redact() {
  sed -E -e 's/(Installation code: ).*/\1***/' -e 's/eyJ[A-Za-z0-9_.-]+/***/g' \
    -e 's/(("|\b)(password|code|link_code|refresh_token|access_token|token|code_verifier)("?[=:] ?"?))[^&" ,}]+/\1***/g' \
    -e 's/Bearer [A-Za-z0-9._~+\/=-]+/Bearer ***/g' -e 's#(invitation\#)[A-Za-z0-9_-]+#\1***#g'
}

collect() {
  local status=$?
  mkdir -p "$artifacts"
  # Whatever failed, a hook included: what is on the screen at the end.
  if (( status != 0 )); then
    adb exec-out screencap -p > "$artifacts/end.png" 2>/dev/null || true
    adb shell 'rm -f /sdcard/dc-ui.xml; uiautomator dump /sdcard/dc-ui.xml' > /dev/null 2>&1 || true
    adb exec-out cat /sdcard/dc-ui.xml 2>/dev/null | redact > "$artifacts/end.xml" || true
    adb shell dumpsys window windows 2>/dev/null | redact > "$artifacts/end.windows.txt" || true
  fi
  adb logcat -d -t 20000 2>/dev/null | redact > "$artifacts/logcat.txt" || true
  docker logs "$E2E_SERVER_CONTAINER" 2>&1 | redact > "$artifacts/server.log" || true
}

# An emulator that has just booted can drop the connection for a moment («device offline»).
phone() {
  local try
  for try in 1 2 3 4 5; do
    adb wait-for-device
    adb "$@" && return 0
    echo "adb $1 failed, try $try" >&2
    sleep 3
  done
  return 1
}

# A freshly booted emulator may still be busy enough for «System UI isn't responding», whose dialog covers the app.
# The dialogs of the system are hidden (the specs look for ANRs and crashes of the app in logcat), and the run starts
# once the boot broadcasts are done and the launcher stays in front with no new ANR.
settle() {
  local launcher anrs focus seen="" calm=0 deadline=$((SECONDS + 300))
  phone shell settings put global hide_error_dialogs 1
  phone logcat -G 16M
  adb wait-for-device
  timeout 240 adb shell am wait-for-broadcast-idle > /dev/null || true
  launcher="$(phone shell cmd package resolve-activity --brief -a android.intent.action.MAIN \
    -c android.intent.category.HOME | tr -d '\r' | tail -n 1)"
  launcher="${launcher%%/*}"
  [[ -n "$launcher" ]] || { echo "no launcher in the emulator" >&2; exit 1; }
  while (( calm < 5 )); do
    (( SECONDS < deadline )) || { echo "the emulator does not settle" >&2; phone shell dumpsys window | grep mCurrentFocus >&2; exit 1; }
    anrs="$(phone logcat -d -b main,system | grep -c 'ANR in ' || true)"
    # A dialog shown before it was hidden.
    focus="$(phone shell dumpsys window | grep 'mCurrentFocus=' || true)"
    if [[ "$focus" == *"Not Responding"* ]]; then
      phone shell am broadcast -a android.intent.action.CLOSE_SYSTEM_DIALOGS > /dev/null
    fi
    phone shell input keyevent HOME
    focus="$(phone shell dumpsys window | grep 'mCurrentFocus=' || true)"
    if [[ "$anrs" == "$seen" && "$focus" == *" $launcher/"* ]]; then
      calm=$((calm + 1))
    else
      calm=0
    fi
    seen="$anrs"
    sleep 2
  done
}

need_build() {
  [[ -f "$apk" && -f "$ca" ]] || { echo "Build the app first: cd $android && ./gradlew assembleDebug" >&2; exit 1; }
}

# The APKs the group `update` publishes: this build with a higher version, signed with the debug key as the installed
# one (next.apk) and with a key made here and thrown away (other.apk). The build output is left as it was.
update_apks() {
  local out="$work/update" keys signer
  signer="$(ls -d "${ANDROID_HOME:?}"/build-tools/*/ | sort -V | tail -n 1)apksigner"
  rm -rf "$out"
  mkdir -p "$out"
  cp "$apk" "$out/installed.apk"
  (cd "$android" && ./gradlew assembleDebug -q -Pdevicecloud.versionName=0.1.2 -Pdevicecloud.versionCode=2)
  cp "$apk" "$out/next.apk"
  cp "$out/installed.apk" "$apk"
  keys="$(mktemp -d)"
  head -c 24 /dev/urandom | base64 > "$keys/pass"
  keytool -genkeypair -keystore "$keys/other.p12" -storetype PKCS12 -storepass:file "$keys/pass" -alias other \
    -keyalg RSA -keysize 2048 -validity 2 -dname 'CN=Not the key of the app'
  "$signer" sign --ks "$keys/other.p12" --ks-key-alias other --ks-pass "file:$keys/pass" --out "$out/other.apk" "$out/next.apk"
  rm -rf "$keys" "$out"/*.idsig
}

case "${1:-}" in
  up)
    need_build
    mkdir -p "$work"
    # The server runs as another user: the key of this throwaway test authority has to be readable.
    install -m 0644 "$generated/assets/generateTestAuthority/devicecloud_test_leaf.p12" "$work/server.p12"
    # The same key for the proxy of the group `protocol`: Node does not read the old encryption Android 10 needs.
    (umask 077 && openssl pkcs12 -legacy -in "$work/server.p12" -passin pass:changeit -nodes -out "$work/proxy.pem")
    update_apks
    rm -rf "$work/packages"
    cp -r "$e2e/agent-packages" "$work/packages"
    bash "$e2e/stack.sh" up
    ;;
  test)
    need_build
    spec=()
    for group in "${@:2}"; do
      [[ "$group" == all ]] && continue
      [[ "$group" =~ ^[a-z0-9-]+$ && -f "$here/$group.spec.ts" ]] || { echo "unknown group: $group" >&2; exit 2; }
      spec+=("$group.spec.ts")
    done
    : "${ANDROID_SERIAL:?run it inside emulator-tests.sh, or set the serial of an emulator}"
    adb install -r -t -d "$apk"
    # The welcome screen of the tips app of the image shows up on its own, over whatever is there.
    adb shell pm disable-user --user 0 com.google.android.apps.tips > /dev/null 2>&1 || true
    # With a WebView older than the app asks for, it shows a notice instead of its web: nothing else can run.
    minimum="$(sed -n 's/.*const val MINIMUM_VERSION = \([0-9]*\).*/\1/p' \
      "$android/devicecloud-backup/src/main/java/app/devicecloud/backup/bridge/WebViewNotice.kt")"
    webview="$(adb shell dumpsys webviewupdate | tr -d '\r' |
      sed -n 's/.*Current WebView package (name, version): ([^,]*, \([0-9]*\)\..*/\1/p')"
    [[ -n "$minimum" && -n "$webview" ]] || { echo "cannot read the WebView versions: '$webview' / '$minimum'" >&2; exit 1; }
    sdk="$(adb shell getprop ro.build.version.sdk | tr -d '\r')"
    echo "API $sdk, WebView $webview, the app asks for $minimum"
    if (( webview < minimum )); then
      # Only Android 10 may get away with the notice: on the others the whole run is the point.
      (( sdk == 29 )) || { echo "the WebView of API $sdk is too old for the run" >&2; exit 1; }
      echo "only the notice of the old WebView is checked"
      export E2E_OLD_WEBVIEW=1
      spec=(webview-notice.spec.ts)
    fi
    settle
    adb reverse "tcp:$port" "tcp:$port"
    adb logcat -c || true
    trap collect EXIT
    cd "$e2e"
    npx playwright test -c android/playwright.config.ts ${spec[@]+"${spec[@]}"}
    ;;
  down)
    bash "$e2e/stack.sh" down
    rm -rf "$work/server.p12" "$work/proxy.pem" "$work/packages" "$work/update"
    ;;
  *) echo "usage: $0 up|test [group...]|down" >&2; exit 2 ;;
esac
