#!/usr/bin/env bash
# Starts the packed test app (placeholder content) in a simulated iPhone, takes pictures and shows
# what it printed. Passes when the main menu is reached; then goes on into a small world by itself.
# Usage: run_simulator.sh <tModLoader.app> <seconds> <out dir>
set -uo pipefail
# limited <seconds> <command>: simctl sometimes never comes back.
limited() { perl -e 'alarm shift; exec @ARGV' "$@"; }
APP="$1"; LIMIT="$2"; OUT="$(mkdir -p "$3" && cd "$3" && pwd)"; ID=cv.o.modport.tmodloader
DEV=$(xcrun simctl list devices available -j | python3 -c '
import json, sys
phones = [(rt, d) for rt, ds in json.load(sys.stdin)["devices"].items() if "iOS" in rt for d in ds if "iPhone" in d["name"]]
# The machine draws without a graphics chip: the smallest screen of the newest iOS version.
small = ["SE", "16e", "17e", "13 mini", "12 mini"]
phones.sort(key=lambda p: ([int(x) for x in p[0].split("iOS-")[1].split("-")], any(n in p[1]["name"] for n in small), "Pro" not in p[1]["name"]))
print(phones[-1][1]["udid"]); print(phones[-1][0], phones[-1][1]["name"], file=sys.stderr)')
xcrun simctl boot "$DEV"; xcrun simctl bootstatus "$DEV" -b | tail -1; sleep 20
xcrun simctl install "$DEV" "$APP" || exit 1
# On a phone an app can't change its own files; in the simulator it could, which hides mistakes.
# Only the stand-ins for Terraria's content are made on demand, inside the app.
INSTALLED="$(xcrun simctl get_app_container "$DEV" $ID app)"
chmod -R a-w "$INSTALLED"; chmod -R u+w "$INSTALLED/game/Terraria"
echo "app installed"; LOGS="$(xcrun simctl get_app_container "$DEV" $ID data)/Documents/Logs"
# Calamity can't make a small world, not on a computer either (terraria/PLAN.md).
WORLD=small; [ -d "$APP/game/Mods" ] && WORLD=medium
export SIMCTL_CHILD_STANDIN_DIR=auto SIMCTL_CHILD_STANDIN_CLOSE_MESSAGES=1 SIMCTL_CHILD_FNA_GRAPHICS_ENABLE_HIGHDPI=0 \
    SIMCTL_CHILD_STANDIN_PLAY=1 SIMCTL_CHILD_STANDIN_WORLD=$WORLD \
    SIMCTL_CHILD_APP_TEST_INSET=50      # this small phone has no island; as if it had one
# Now and then the simulator doesn't answer at all; then once more, after restarting it.
for try in 1 2 3; do
    xcrun simctl launch "$DEV" $ID & LAUNCH=$!
    for w in $(seq 1 180); do kill -0 $LAUNCH 2>/dev/null || break; sleep 1; done
    kill -0 $LAUNCH 2>/dev/null || break
    echo "the simulator doesn't start the app (try $try); app running: $(pgrep -x ModLoaderApp | tr '\n' ' ')"
    kill $LAUNCH; xcrun simctl shutdown "$DEV"; sleep 10; xcrun simctl boot "$DEV"; xcrun simctl bootstatus "$DEV" -b | tail -1; sleep 20
done
SECONDS=0
while [ $SECONDS -lt "$LIMIT" ]; do
    sleep 10
    PID=$(pgrep -x ModLoaderApp | head -1)
    [ -n "$PID" ] || { echo "the app closed after about $SECONDS s"; break; }
    sudo renice 20 -p "$PID" >/dev/null 2>&1       # leave the machine some time for itself
    USE=$(ps -o rss=,%cpu= -p "$PID"); MB=$(echo $USE | cut -d' ' -f1); MB=$(( ${MB:-0} / 1024 ))
    echo "$SECONDS s: $MB MB, $(echo $USE | cut -d' ' -f2)% cpu, console $(du -k "$LOGS/console.txt" 2>/dev/null | cut -f1) KB; $(grep "\[client\]" "$LOGS/console.txt" 2>/dev/null | tail -1 | sed 's/.*\[client\]//' | cut -c1-110)"
    [ $MB -gt 7000 ] && { echo "stopped: too much memory"; kill -9 "$PID"; break; }
    timeout_shot="$OUT/$(printf %03d $SECONDS)s.png"
    limited 30 xcrun simctl io "$DEV" screenshot "$timeout_shot" >/dev/null 2>&1
    cp "$LOGS/console.txt" "$LOGS/client.log" "$OUT/" 2>/dev/null
    grep -q "Fatal Error" "$LOGS/console.txt" && { echo "the game stopped with an error"; break; }
    if grep -q "menu 0, in menu True, splash False" "$LOGS/console.txt" 2>/dev/null; then
        reached=1
    fi
    # Once in the world: to another app and back, as a player does.
    if [ -z "${LEFT:-}" ] && grep -q "\[play\] in the world" "$LOGS/console.txt" 2>/dev/null; then
        LEFT=1; limited 120 xcrun simctl launch "$DEV" com.apple.Preferences >/dev/null; sleep 25; limited 120 xcrun simctl launch "$DEV" $ID
        sleep 5; grep "\[host\] \(in the background\|back\|not saved\)" "$LOGS/console.txt" | cut -c1-200
    fi
    grep -q "\[play\] \(finished\|stopped\)" "$LOGS/console.txt" 2>/dev/null && break
done
limited 60 xcrun simctl terminate "$DEV" $ID 2>/dev/null
grep "\[play\]" "$LOGS/console.txt" | cut -c1-220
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
echo "refused writes: $(grep -c "is denied" "$LOGS/console.txt"), client.log: $(wc -l < "$LOGS/client.log") lines"
grep "\[music\]" "$LOGS/console.txt" | cut -c1-200
grep -q "\[music\] plays" "$LOGS/console.txt" || { echo "music doesn't work"; exit 1; }
grep -q "is denied" "$LOGS/console.txt" && { echo "it tries to write into the app"; exit 1; }
grep -q "\[play\] stopped" "$LOGS/console.txt" && { echo "it didn't get through its practice game"; exit 1; }
if [ -n "${LEFT:-}" ]; then
    grep -q "\[host\] in the background, saving" "$LOGS/console.txt" && grep -q "\[host\] back" "$LOGS/console.txt" &&
        ! grep -q "\[host\] not saved" "$LOGS/console.txt" || { echo "going to another app and back doesn't work"; exit 1; }
fi
echo "hooks: $(grep -o "interp-hooks\] summary: .*" "$LOGS/console.txt" | tail -1 | cut -d' ' -f3-)"
FAILED=$(grep -o "interp-hooks\] failed: .*" "$LOGS/console.txt" | cut -d' ' -f3- | sort -u)
[ -z "$FAILED" ] || { echo "these changes by mods don't work (missing in hook-list.txt?):"; echo "$FAILED"; exit 1; }
[ -n "${reached:-}" ] && echo "MAIN MENU REACHED IN THE SIMULATED IPHONE" || { echo "main menu not reached"; exit 1; }
