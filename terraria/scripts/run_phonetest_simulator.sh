#!/usr/bin/env bash
# Installs the simulator build of the phone test in a simulated iPhone, waits for the result and
# takes pictures. Then makes it crash on purpose to see that the next start explains what happened.
# Usage: run_phonetest_simulator.sh <PhoneTest.app> <out dir>
set -uo pipefail
APP="$1"; OUT="$(mkdir -p "$2" && cd "$2" && pwd)"; ID=cv.o.modport.phonetest
DEV=$(xcrun simctl list devices available -j | python3 -c '
import json, sys
phones = [(rt, d) for rt, ds in json.load(sys.stdin)["devices"].items() if "iOS" in rt for d in ds if "iPhone" in d["name"]]
phones.sort(key=lambda p: ([int(x) for x in p[0].split("iOS-")[1].split("-")], "Pro Max" in p[1]["name"]))
print(phones[-1][1]["udid"]); print(phones[-1][0], phones[-1][1]["name"], file=sys.stderr)')
xcrun simctl boot "$DEV"; xcrun simctl bootstatus "$DEV" -b | tail -1
xcrun simctl install "$DEV" "$APP" || exit 1
DATA=$(xcrun simctl get_app_container "$DEV" $ID data)
wait_result() { for i in $(seq 1 "$1"); do grep -q "RESULT:" "$DATA/Documents/results.txt" 2>/dev/null && return 0; sleep 2; done; return 1; }

xcrun simctl launch "$DEV" $ID
wait_result 90; ok=$?
sleep 3; xcrun simctl io "$DEV" screenshot "$OUT/1-finished.png"
echo "===== results"; cat "$DATA/Documents/results.txt"
echo "===== console"; tail -60 "$DATA/Documents/console.txt"
cp "$DATA/Documents/results.txt" "$OUT/"
[ $ok = 0 ] && grep -q "RESULT: ALL" "$OUT/results.txt" && pass=0 || pass=1

xcrun simctl terminate "$DEV" $ID
SIMCTL_CHILD_PHONETEST_CRASH=1 xcrun simctl launch "$DEV" $ID; sleep 15
xcrun simctl launch "$DEV" $ID; sleep 5
xcrun simctl io "$DEV" screenshot "$OUT/2-after-a-crash.png"
exit $pass
