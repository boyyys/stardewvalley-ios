#!/usr/bin/env bash
# Starts tModLoader's real client (windowed, software graphics, OpenGL ES 3 as on an iPhone) with
# stand-in content and takes a picture every 10 seconds.
# Without music: Terraria's music banks have no stand-in. Sound effects play into a dummy device.
# Usage: run_client.sh <work dir with tml/, save/ and tmlpatch/> <dotnet> <seconds> <pictures dir>
set -uo pipefail
W="$1"; DOTNET="$2"; SECONDS_MAX="$3"; SHOTS="$(mkdir -p "$4" && cd "$4" && pwd)"
HERE="$(cd "$(dirname "$0")" && pwd)"; TML="$W/tml"
one() { find "$TML/Libraries" -name "$1" -path "*$2*" | sort -V | tail -1; }
if [ ! -f "$TML/standin.dll" ]; then
    dotnet build "$HERE/standin.csproj" -c Release -o "$W/standin" --nologo -v q -p:TML="$TML" \
        -p:FNA="$(one FNA.dll "")" -p:RELOGIC="$(one ReLogic.dll "")" -p:Detour="$(one MonoMod.RuntimeDetour.dll lib)" -p:WITH_INSET=1 || exit 1
    cp "$W/standin/standin.dll" "$TML/"
    python3 "$HERE/../add_to_deps.py" "$TML/tModLoader.deps.json" standin
    dotnet "$W/tmlpatch/tmlpatch.dll" "$TML/tModLoader.dll" "$W/tModLoader.patched.dll" \
        "call:Terraria.Program::RunGame=$W/standin/standin.dll|StandIn::Early" \
        "call:Terraria.Main::InitTMLContentManager=$W/standin/standin.dll|StandIn::Run" \
        "call:Terraria.Main::DoDraw=$W/standin/standin.dll|StandIn::Frame" \
        "call:Terraria.Main::DoDraw=$W/standin/standin.dll|Balance::Before" \
        "after:Terraria.Player::ItemCheck_StartActualUse=$W/standin/standin.dll|GameActions::TurnAtStart" \
        "call:Terraria.Player::ItemCheck=$W/standin/standin.dll|GameActions::TurnWhile" \
        "unless:Terraria.Main::DrawCursor=$W/standin/standin.dll|GameActions::HidePointer" \
        "unless:Terraria.Main::DrawThickCursor=$W/standin/standin.dll|GameActions::HidePointer" \
        "nothrow:Terraria.Mount::Initialize" \
        "adjust:Terraria.GameInput.PlayerInput::SetZoom_UI>Terraria.Main::screenWidth=$W/standin/standin.dll|Inset::Width" \
        "adjust:Terraria.GameInput.PlayerInput::SetZoom_UI>Terraria.Main::mouseX=$W/standin/standin.dll|Inset::Mouse" \
        "adjust:Terraria.GameInput.PlayerInput::SetZoom_UI>Terraria.Main::lastMouseX=$W/standin/standin.dll|Inset::Mouse" \
        "swap:Terraria.Audio.LegacyAudioSystem::.ctor@Terraria.Main::LoadContent=$W/standin/standin.dll|StandIn::NoMusic" \
        "true:Terraria.Social.Steam.SteamedWraps::TryInitViaGameServer" || exit 1
    mv "$W/tModLoader.patched.dll" "$TML/tModLoader.dll"
fi
mkdir -p "$W/Terraria/Content/Images"
python3 "$HERE/make_fonts.py" "$W/Terraria/Content"

export DISPLAY=:77 STANDIN_DIR="$W/Terraria/Content" SDL_AUDIODRIVER=dummy STANDIN_CLOSE_MESSAGES=1
export FNA3D_FORCE_DRIVER=OpenGL FNA3D_OPENGL_FORCE_ES3=1 LIBGL_ALWAYS_SOFTWARE=1 DOTNET_ROLL_FORWARD=Major
Xvfb :77 -screen 0 1280x720x24 >/dev/null 2>&1 & XPID=$!
sleep 2
cd "$TML"
"$DOTNET" tModLoader.dll -nosteam -console -tmlsavedirectory "$W/save" > "$W/client.out" 2>&1 & PID=$!
if [ -n "${CLIENT_HEAP:-}" ]; then
    # Right after the mods have loaded, and again when it has settled.
    for i in $(seq 1 150); do sleep 1; grep -q "memory cleanup, mods loaded" "$W/client.out" && break; done
    grep "memory cleanup" "$W/client.out"; bash "$HERE/heap.sh" $PID "$W"
fi
trace() {      # <name> <seconds>
    export PATH="$PATH:$HOME/.dotnet/tools"; which dotnet-trace >/dev/null || dotnet tool install -g dotnet-trace 2>&1 | tail -1
    local how out="$W/$1.nettrace" f fps span; span=$(printf '00:%02d:%02d' $(($2 / 60)) $(($2 % 60)))
    for how in "--profile dotnet-sampled-thread-time" "--providers Microsoft-DotNETCore-SampleProfiler"; do
        (cd "$W" && DISPLAY= dotnet-trace collect -p $PID --duration $span $how --format Speedscope -o "$out" 2>&1 | tail -3)
        f=$(ls "$W/$1"*.speedscope.json 2>/dev/null | head -1); [ -n "$f" ] && break
    done
    [ -n "$f" ] || { echo "no profile"; return; }
    fps=$(grep "in menu False" "$W/client.out" | tail -3 | grep -o "[0-9]* fps" | tr -dc '0-9\n' | awk '{s+=$1} END {print NR ? s/NR : 0}')
    python3 "$HERE/profile.py" "$f" "$(echo "$fps * $2" | bc)" > "$SHOTS/profile-$1.txt" 2>&1; head -60 "$SHOTS/profile-$1.txt"
    gzip -c "$f" > "$SHOTS/$1.speedscope.json.gz"
}
for i in $(seq 1 $((SECONDS_MAX / 10))); do
    sleep 10
    # Where the time goes: CLIENT_TRACE=run while the practice player runs around (STANDIN_RUN=seconds,
    # STANDIN_FIGHT=1 for a crowded fight), CLIENT_TRACE=world while it makes a world, or run,world.
    case "${CLIENT_TRACE:-}" in *world*) [ -z "${TRACED_WORLD:-}" ] && grep -q "\[play\] making a" "$W/client.out" && { TRACED_WORLD=1; trace world 200; } ;; esac
    case "${CLIENT_TRACE:-}" in *run*|1) [ -z "${TRACED:-}" ] && grep -q "\[play\] running" "$W/client.out" && { TRACED=1; sleep 8; trace run 24; } ;; esac
    # "Continue" on the message about the missing sound device, then "OK" on tModLoader's welcome;
    # also shows that clicks arrive.
    if [ $i -ge 3 ] && tail -n 3 "$W/client.out" | grep -q "menu 888"; then
        xdotool mousemove 560 624 sleep 0.3 mousedown 1 sleep 0.2 mouseup 1
    fi
    import -window root "$SHOTS/$(printf %03d $((i * 10)))s.png" 2>/dev/null
    if [ -n "${CLIENT_HEAP:-}" ] && [ $i -ge 12 ] && tail -n 2 "$W/client.out" | grep -q "menu 0"; then
        bash "$HERE/heap.sh" $PID "$W"; break
    fi
    grep -q "\[play\] \(finished\|stopped\)" "$W/client.out" && break
    kill -0 $PID 2>/dev/null || { echo "the client ended by itself after about $((i * 10)) s"; break; }
done
kill $PID 2>/dev/null; sleep 2; kill -9 $PID 2>/dev/null; kill $XPID 2>/dev/null
LOG="$TML/tModLoader-Logs/client.log"
echo "===== client output"; grep "\[client\]" "$W/client.out" | tail -${CLIENT_LINES:-40}
grep -h "Pictures kept at half size" "$LOG" "$W/client.out" 2>/dev/null | sed 's/.*\(Pictures\)/\1/' | sort -u | tail -3
echo "===== client.log, $(wc -l < "$LOG") lines; kinds of errors"
grep -E "^[A-Za-z.]+(Exception|Error)\b" "$LOG" | cut -c1-200 | sort | uniq -c | sort -rn | head -12
echo "--- first one"; grep -m1 -A25 -E "^[A-Za-z.]+Exception\b" "$LOG" | cut -c1-230
echo "--- end"; tail -45 "$LOG" | cut -c1-230
cp "$LOG" "$W/client.out" "$SHOTS/" 2>/dev/null
echo "===== hooks: $(grep -o "interp-hooks\] summary: .*" "$W/client.out" | tail -1 | cut -d' ' -f3-)"
FAILED=$(grep -o "interp-hooks\] failed: .*" "$W/client.out" | cut -d' ' -f3- | sort -u)
rm -f "$LOG"
grep -q "\[client\].*menu 0, in menu True, splash False" "$W/client.out" && echo "TITLE SCREEN REACHED" || { echo "title screen not reached"; exit 1; }
[ -z "$FAILED" ] || { echo "these changes by mods don't work (missing in terraria/app/hook-list.txt?):"; echo "$FAILED"; exit 1; }
