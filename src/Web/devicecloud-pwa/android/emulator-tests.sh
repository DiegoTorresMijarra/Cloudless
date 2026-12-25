#!/usr/bin/env bash
# Runs the instrumented tests in a throwaway emulator, with the SDK tools only (app-android.md §2.5, Q105).
#
#   android/emulator-tests.sh [--api 36|29] [--task <gradle task>] [-- <more gradle arguments>]
#   android/emulator-tests.sh [--api 36|29] --exec -- <command> [<argument>...]
#
# With --exec it runs that command in the booted emulator instead of Gradle (tests/E2E/android/run.sh): ANDROID_SERIAL
# names the emulator and adb is in the PATH.
# Needs ANDROID_HOME, a JDK 21, `npm ci` in the PWA folder and KVM. It creates its own AVD, starts its own emulator,
# and stops only that one. Logs go to android/build/emulator/.
#
# EMULATOR_PORT (5580), BOOT_TIMEOUT in seconds (600) and EMULATOR_ACCEL (on; "off" runs without KVM, very slow).
set -euo pipefail

usage() { sed -n '2,13p' "$0" >&2; exit 2; }
fail() { echo "emulator-tests: $1" >&2; exit 1; }

api=36
plugin_tests=":devicecloud-backup:connectedDebugAndroidTest"
task="$plugin_tests"
exec_command=no
while [ $# -gt 0 ]; do
  case "$1" in
    --api) api="${2:-}"; shift 2 ;;
    --task) task="${2:-}"; shift 2 ;;
    --exec) exec_command=yes; shift ;;
    --) shift; break ;;
    *) usage ;;
  esac
done

# google_apis, not google_apis_playstore: it allows `adb root`. sdkmanager pins the API level and the variant; it
# offers no way to pin the revision of an image or of the emulator.
case "$api" in
  36 | 29) image="system-images;android-$api;google_apis;x86_64" ;;
  *) fail "unsupported API level '$api' (36 or 29)" ;;
esac

here="$(cd "$(dirname "$0")" && pwd)"
sdk="${ANDROID_HOME:?ANDROID_HOME is not set}"
port="${EMULATOR_PORT:-5580}"
serial="emulator-$port"
boot_timeout="${BOOT_TIMEOUT:-600}"
accel="${EMULATOR_ACCEL:-on}"
adb="$sdk/platform-tools/adb"
tools="$sdk/cmdline-tools/latest/bin"
logs="$here/build/emulator"
if [ "$accel" != off ] && [ ! -w /dev/kvm ]; then fail "/dev/kvm is not writable (EMULATOR_ACCEL=off to do without)"; fi

# Process substitution: with a pipe, `yes` dying of SIGPIPE would fail the script.
"$tools/sdkmanager" "platform-tools" "emulator" "platforms;android-36" "build-tools;35.0.0" "build-tools;36.0.0" \
  "$image" < <(yes) > /dev/null

"$adb" start-server
if "$adb" devices | grep -q "^${serial}[[:space:]]"; then fail "$serial is already in use (set EMULATOR_PORT)"; fi

rm -rf "$logs"
mkdir -p "$logs"
work="$(mktemp -d)"
emulator_pid=""
logcat_pid=""

cleanup() {
  status=$?
  trap - EXIT
  if [ -n "$logcat_pid" ]; then kill "$logcat_pid" 2> /dev/null || true; fi
  if [ -n "$emulator_pid" ] && kill -0 "$emulator_pid" 2> /dev/null; then
    timeout 20 "$adb" -s "$serial" emu kill > /dev/null 2>&1 || true
    timeout 60 tail --pid="$emulator_pid" -f /dev/null || kill -9 "$emulator_pid" 2> /dev/null || true
  fi
  rm -rf "$work"
  exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT TERM

# avdmanager and the emulator must look for the AVD in the same place.
export ANDROID_AVD_HOME="$work/avd"
mkdir -p "$ANDROID_AVD_HOME"
"$tools/avdmanager" create avd --force --name dc-test --package "$image" --device pixel_5 <<< no > /dev/null
# With 2 GB, API 36 with two users, the WebView and the browser runs out of memory and Android kills the app under test.

"$sdk/emulator/emulator" -avd dc-test -port "$port" -accel "$accel" -gpu swiftshader_indirect \
  -no-window -no-audio -no-boot-anim -no-snapshot -camera-back none -memory 4096 > "$logs/emulator.log" 2>&1 &
emulator_pid=$!

shell() { timeout 120 "$adb" -s "$serial" shell "$@" 2> /dev/null | tr -d '\r'; }

deadline=$((SECONDS + boot_timeout))
# Polls a condition of the device until it holds, the emulator dies or the boot time is over.
wait_until() {
  local what="$1"
  shift
  until "$@"; do
    kill -0 "$emulator_pid" 2> /dev/null || { tail -n 40 "$logs/emulator.log" >&2; fail "the emulator stopped"; }
    [ "$SECONDS" -lt "$deadline" ] || { tail -n 40 "$logs/emulator.log" >&2; fail "timed out waiting for $what"; }
    sleep 2
  done
}
booted() { [ "$(shell getprop sys.boot_completed)" = 1 ]; }
package_manager_up() { shell pm path android | grep -q '^package:'; }
storage_mounted() {
  shell sm list-volumes all | grep -Eq '^emulated(;[0-9]+)? mounted' && shell 'ls /sdcard/Android && echo ok' | grep -qx ok
}

wait_until "sys.boot_completed" booted
"$adb" -s "$serial" logcat -v threadtime > "$logs/logcat.txt" &
logcat_pid=$!
wait_until "the package manager" package_manager_up
wait_until "the shared storage" storage_mounted
echo "emulator-tests: API $api booted in $SECONDS s"

for scale in window_animation_scale transition_animation_scale animator_duration_scale; do
  shell settings put global "$scale" 0
done
shell svc power stayon true
# No swipe lockscreen over the tests; a PIN set by one of them still locks.
shell locksettings set-disabled true
shell input keyevent KEYCODE_WAKEUP
shell wm dismiss-keyguard

cd "$here"
export ANDROID_SERIAL="$serial"
if [ "$exec_command" = yes ]; then
  [ $# -gt 0 ] || usage
  PATH="$sdk/platform-tools:$PATH" "$@"
  exit
fi
if [ "$task" != "$plugin_tests" ]; then
  ./gradlew "$task" "$@"
  exit
fi

# The tests that lock the device go last and apart: a PIN pad left on the screen would fail every later test.
filter="-Pandroid.testInstrumentationRunnerArguments"
locking=app.devicecloud.backup.platform.LocksTheDevice
status=0
./gradlew "$task" "$filter.notAnnotation=$locking" "$@" || status=$?
# The second run replaces the results of the plugin: keep the ones of the first with the logs.
mkdir -p "$logs/main-run"
for results in reports/androidTests outputs/androidTest-results outputs/connected_android_test_additional_output; do
  if [ -d "devicecloud-backup/build/$results" ]; then cp -r "devicecloud-backup/build/$results" "$logs/main-run/"; fi
done
./gradlew "$plugin_tests" "$filter.annotation=$locking" || status=$?
exit "$status"
