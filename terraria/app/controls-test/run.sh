#!/usr/bin/env bash
# Builds the small app with only the touch controls and lets a finger try them in a simulated iPhone.
# Usage: run.sh <out dir>   (pictures and the log go there)
set -euo pipefail
OUT="$(mkdir -p "$1" && cd "$1" && pwd)"; W="$(mktemp -d)"
cp -R "$(dirname "$0")" "$W/test"; cp -R "$(dirname "$0")/../native" "$W/native"; cd "$W/test"
command -v xcodegen >/dev/null || HOMEBREW_NO_AUTO_UPDATE=1 brew install -q xcodegen
xcodegen generate --quiet
DEV=$(xcrun simctl list devices available -j | python3 -c '
import json, sys
phones = [(rt, d) for rt, ds in json.load(sys.stdin)["devices"].items() if "iOS" in rt for d in ds if "iPhone" in d["name"]]
phones.sort(key=lambda p: ("Pro Max" in p[1]["name"], [int(x) for x in p[0].split("iOS-")[1].split("-")], p[1]["name"]))
print(phones[-1][1]["udid"]); print(phones[-1][0], phones[-1][1]["name"], file=sys.stderr)')
export TEST_RUNNER_PICTURES="$OUT"
build() { xcodebuild "$1" -project ControlsTest.xcodeproj -scheme Finger -destination "id=$DEV" -derivedDataPath "$W/build" "${@:2}" >> "$OUT/log.txt" 2>&1; }
build build-for-testing || { grep "error: " "$OUT/log.txt"; exit 1; }
# A simulated iPhone that has just started is too slow to open an app in time.
xcrun simctl boot "$DEV" 2>/dev/null || true; xcrun simctl bootstatus "$DEV" -b | tail -1; sleep 45
xcrun simctl install "$DEV" "$W/build/Build/Products/Debug-iphonesimulator/ControlsTest.app"
xcrun simctl launch "$DEV" cv.o.modport.ControlsTest; sleep 10
build test-without-building -retry-tests-on-failure -test-iterations 3 && RESULT=passed || RESULT=failed
grep -E "warning: |error: |Test Case .*(passed|failed)|Executed" "$OUT/log.txt" | sort -u | cut -c1-260 | head -60
[ $RESULT = passed ] && echo "THE CONTROLS WORK" || { tail -40 "$OUT/log.txt"; exit 1; }
