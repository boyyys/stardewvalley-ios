#!/usr/bin/env bash
# Downloads tModLoader (latest stable, public GitHub release) and, if asked, the mods
# from the Steam Workshop (anonymous steamcmd, the way tModLoader's own server tools do).
# Usage: prepare.sh <work dir> <vanilla|calamity>
set -euo pipefail
W="$(mkdir -p "$1" && cd "$1" && pwd)"
MODS="$2"
HERE="$(cd "$(dirname "$0")" && pwd)"

cd "$W"
TAG=$(curl -fsSL -H "Authorization: Bearer ${GH_TOKEN:-}" https://api.github.com/repos/tModLoader/tModLoader/releases/latest \
      | python3 -c "import sys,json; print(json.load(sys.stdin)['tag_name'])")
echo "tModLoader stable release: $TAG"
echo "$TAG" > tml-version.txt
curl -fsSL --retry 5 -o tModLoader.zip "https://github.com/tModLoader/tModLoader/releases/download/$TAG/tModLoader.zip"
rm -rf tml && mkdir tml && unzip -q tModLoader.zip -d tml && rm tModLoader.zip
cat tml/tModLoader.runtimeconfig.json

SAVE="$W/save"
rm -rf "$SAVE" && mkdir -p "$SAVE/Mods" "$SAVE/Worlds"

if [ "$MODS" = calamity ]; then
    sudo dpkg --add-architecture i386 >/dev/null
    sudo apt-get update -qq >/dev/null
    sudo apt-get install -y -qq lib32gcc-s1 lib32stdc++6 >/dev/null
    mkdir -p steamcmd
    curl -fsSL --retry 5 https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz | tar -xz -C steamcmd
    # 2824688072 = Calamity Mod, 2824688266 = Calamity Mod Music (required), 2825583251 = More Accessory Slots
    for attempt in 1 2 3; do
        ./steamcmd/steamcmd.sh +force_install_dir "$W/ws" +login anonymous \
            +workshop_download_item 1281930 2824688072 \
            +workshop_download_item 1281930 2824688266 \
            +workshop_download_item 1281930 2825583251 +quit || true
        n=$(find "$W/ws" -name '*.tmod' 2>/dev/null | wc -l)
        [ "$n" -ge 3 ] && break
        echo "steamcmd attempt $attempt got $n .tmod files; retrying"
    done
    find "$W/ws" -name '*.tmod' | sort
    python3 "$HERE/pick_mods.py" "$W/ws" "$TAG" "$SAVE/Mods"
else
    echo '[]' > "$SAVE/Mods/enabled.json"
fi
ls -la "$SAVE/Mods"
cat "$SAVE/Mods/enabled.json"
