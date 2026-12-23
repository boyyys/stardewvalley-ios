#!/usr/bin/env bash
# Starts the packed test app (placeholder content) in a simulated iPhone, takes pictures and shows
# what it printed. Passes when the main menu is reached.
# Usage: run_simulator.sh <tModLoader.app> <seconds> <out dir>
set -uo pipefail
APP="$1"; LIMIT="$2"; OUT="$(mkdir -p "$3" && cd "$3" && pwd)"; ID=cv.o.modport.tmodloader
DEV=$(xcrun simctl list devices available -j | python3 -c '
import json, sys
phones = [(rt, d) for rt, ds in json.load(sys.stdin)["devices"].items() if "iOS" in rt for d in ds if "iPhone" in d["name"]]
phones.sort(key=lambda p: ([int(x) for x in p[0].split("iOS-")[1].split("-")], "Pro Max" in p[1]["name"]))
print(phones[-1][1]["udid"]); print(phones[-1][0], phones[-1][1]["name"], file=sys.stderr)')
xcrun simctl boot "$DEV"; xcrun simctl bootstatus "$DEV" -b | tail -1; sleep 20
xcrun simctl install "$DEV" "$APP" || exit 1
echo "app installed"; LOGS="$(xcrun simctl get_app_container "$DEV" $ID data)/Documents/Logs"
export SIMCTL_CHILD_STANDIN_DIR=auto SIMCTL_CHILD_STANDIN_CLOSE_MESSAGES=1 SIMCTL_CHILD_SDL_AUDIODRIVER=none
xcrun simctl launch "$DEV" $ID
for i in $(seq 1 $((LIMIT / 15))); do
    sleep 15
    xcrun simctl io "$DEV" screenshot "$OUT/$(printf %03d $((i * 15)))s.png" >/dev/null 2>&1
    grep -q "menu 0, in menu True, splash False" "$LOGS/console.txt" 2>/dev/null && [ -z "${reached:-}" ] && reached=$i
    [ -n "${reached:-}" ] && [ $i -ge $((reached + 3)) ] && break
    xcrun simctl spawn "$DEV" launchctl list 2>/dev/null | grep -q "$ID" || { echo "the app closed after about $((i * 15)) s"; break; }
done
echo "===== console.txt"; grep -v "^\[app\] precompiled" "$LOGS/console.txt" | cut -c1-240 | head -30; echo ...; tail -45 "$LOGS/console.txt" | cut -c1-240
echo "===== client.log"; tail -40 "$LOGS/client.log" | cut -c1-240
cp "$LOGS/console.txt" "$LOGS/client.log" "$OUT/" 2>/dev/null
CRASH=$(ls -t ~/Library/Logs/DiagnosticReports/ModLoaderApp* 2>/dev/null | head -1)
if [ -n "$CRASH" ]; then
    echo "===== crash report"; cp "$CRASH" "$OUT/"
    python3 - "$CRASH" <<'P'
import json, sys
head, _, body = open(sys.argv[1]).read().partition("\n")
d = json.loads(body); print(d.get("exception"), d.get("termination"))
t = d["threads"][d.get("faultingThread", 0)]
for f in t["frames"][:30]: print("  ", d["usedImages"][f["imageIndex"]].get("name"), f.get("symbol", hex(f["imageOffset"])))
P
fi
[ -n "${reached:-}" ] && echo "MAIN MENU REACHED IN THE SIMULATED IPHONE" || { echo "main menu not reached"; exit 1; }
