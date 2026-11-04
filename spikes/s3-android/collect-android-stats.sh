#!/usr/bin/env bash
# S3 - collect battery, job and foreground-service data from the phone via adb (run on the laptop).
# Usage: collect-android-stats.sh reset|dump <package=com.devicecloud.app> [out_dir=./android-stats]
set -euo pipefail
mode="$1"; pkg="${2:-com.devicecloud.app}"; out="${3:-./android-stats}"
case "$mode" in
  reset)
    adb shell dumpsys batterystats --reset
    adb shell dumpsys battery set level 100 >/dev/null 2>&1 || true
    echo "batterystats reset; unplug the charger and start the test" ;;
  dump)
    mkdir -p "$out"
    ts="$(date +%Y%m%dT%H%M%S)"
    adb shell getprop ro.build.version.release        >"$out/$ts-android-version.txt"
    adb shell dumpsys batterystats --charged "$pkg"   >"$out/$ts-batterystats.txt"
    adb shell dumpsys jobscheduler "$pkg"             >"$out/$ts-jobscheduler.txt"
    adb shell dumpsys activity services "$pkg"        >"$out/$ts-services.txt"
    adb shell dumpsys deviceidle                      >"$out/$ts-deviceidle.txt"
    adb logcat -d -v time | grep -i -E "$pkg|ForegroundService|JobScheduler|WorkManager|timeout" >"$out/$ts-logcat.txt" || true
    echo "saved to $out" ;;
  *) echo "usage: $0 reset|dump" >&2; exit 1 ;;
esac
