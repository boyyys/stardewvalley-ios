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

pid() { xcrun simctl spawn "$DEV" launchctl list | awk -v id="$ID" 'index($3, id) { print $1; exit }'; }
picture() { xcrun simctl io "$DEV" screenshot "$OUT/$1.png" 2>/dev/null; echo "picture $1, app process: $(pid)"; }

sleep 20   # a freshly started simulator can cover the app with the home screen
xcrun simctl launch "$DEV" $ID
sleep 8; picture 0-running
wait_result 90; ok=$?
sleep 3; before=$(pid)
xcrun simctl launch "$DEV" $ID; sleep 2; picture 1-finished   # brings the running app to the front
[ -n "$before" ] && [ "$before" = "$(pid)" ] || { echo "the app closed after the checks"; ok=1; }
echo "===== results"; cat "$DATA/Documents/results.txt"
echo "===== console"; tail -60 "$DATA/Documents/console.txt"
cp "$DATA/Documents/results.txt" "$OUT/"
[ $ok = 0 ] && grep -q "RESULT: ALL" "$OUT/results.txt" && pass=0 || pass=1

echo "===== crash on purpose"
xcrun simctl terminate "$DEV" $ID; sleep 2
SIMCTL_CHILD_PHONETEST_CRASH=1 xcrun simctl launch "$DEV" $ID
for i in $(seq 1 60); do sleep 2; [ -z "$(pid)" ] && break; done
tail -2 "$DATA/Documents/results.txt"
grep -q "RESULT:" "$DATA/Documents/results.txt" && { echo "it did not crash"; pass=1; }
xcrun simctl launch "$DEV" $ID; sleep 6; picture 2-after-a-crash
ls ~/Library/Logs/DiagnosticReports 2>/dev/null | grep -i phonetest
exit $pass
