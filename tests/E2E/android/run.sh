#!/usr/bin/env bash
# End-to-end test of the Android app against the real server (issue 0254).
#   run.sh up              starts the stack (server, PostgreSQL, RustFS) with TLS on https://localhost:8443
#   run.sh test [group]    in a booted emulator (emulator-tests.sh): installs the app and runs a group, or all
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
export ANDROID_E2E_PACKAGES="${ANDROID_E2E_PACKAGES:-$e2e/agent-packages}"
export NODE_EXTRA_CA_CERTS="$ca"

# Installation codes, tokens, link codes and passwords do not leave the job.
redact() {
  sed -E -e 's/(Installation code: ).*/\1***/' -e 's/eyJ[A-Za-z0-9_.-]+/***/g' \
    -e 's/(("|\b)(password|code|link_code|refresh_token|access_token|token|code_verifier)("?[=:] ?"?))[^&" ,}]+/\1***/g' \
    -e 's/Bearer [A-Za-z0-9._~+\/=-]+/Bearer ***/g' -e 's#(invitation\#)[A-Za-z0-9_-]+#\1***#g'
}

collect() {
  mkdir -p "$artifacts"
  adb logcat -d -t 20000 2>/dev/null | redact > "$artifacts/logcat.txt" || true
  docker logs "$E2E_SERVER_CONTAINER" 2>&1 | redact > "$artifacts/server.log" || true
}

need_build() {
  [[ -f "$apk" && -f "$ca" ]] || { echo "Build the app first: cd $android && ./gradlew assembleDebug" >&2; exit 1; }
}

case "${1:-}" in
  up)
    need_build
    mkdir -p "$work"
    # The server runs as another user: the key of this throwaway test authority has to be readable.
    install -m 0644 "$generated/assets/generateTestAuthority/devicecloud_test_leaf.p12" "$work/server.p12"
    bash "$e2e/stack.sh" up
    ;;
  test)
    need_build
    group="${2:-all}"
    spec=()
    if [[ "$group" != all ]]; then
      [[ "$group" =~ ^[a-z0-9-]+$ && -f "$here/$group.spec.ts" ]] || { echo "unknown group: $group" >&2; exit 2; }
      spec=("$group.spec.ts")
    fi
    : "${ANDROID_SERIAL:?run it inside emulator-tests.sh, or set the serial of an emulator}"
    adb install -r -t "$apk"
    adb reverse "tcp:$port" "tcp:$port"
    adb logcat -c || true
    trap collect EXIT
    cd "$e2e"
    npx playwright test -c android/playwright.config.ts ${spec[@]+"${spec[@]}"}
    ;;
  down)
    bash "$e2e/stack.sh" down
    rm -f "$work/server.p12"
    ;;
  *) echo "usage: $0 up|test [group]|down" >&2; exit 2 ;;
esac
