#!/usr/bin/env bash
# Runs pack.py on GitHub the way the owner's Mac will, but with placeholder content and the test
# library of terraria-scout/client, since there is no Terraria here. The result is deleted with
# the machine: it holds tModLoader's precompiled code.
# Usage: test_pack.sh <kit dir> <work dir> [ipa] [folder with the .tmod files]
# With "ipa" pack.py also downloads tModLoader itself and writes the .ipa file, as for the owner.
set -euo pipefail
KIT="$(cd "$1" && pwd)"; W="$(mkdir -p "$2" && cd "$2" && pwd)"
CLIENT="$(cd "$(dirname "$0")/../../terraria-scout/client" && pwd)"
bash "$CLIENT/../prepare.sh" "$W" vanilla | tail -3
TML="$W/tml"
one() { find "$TML/Libraries" -name "$1" -path "*$2*" | sort -V | tail -1; }
dotnet build "$CLIENT/standin.csproj" -c Release -o "$W/standin" --nologo -v q -p:TML="$TML" \
    -p:FNA="$(one FNA.dll "")" -p:RELOGIC="$(one ReLogic.dll "")" -p:Detour="$(one MonoMod.RuntimeDetour.dll lib)"
python3 -m pip install -q --break-system-packages pillow 2>&1 | tail -1
mkdir -p "$W/Terraria/Content/Images"; python3 "$CLIENT/make_fonts.py" "$W/Terraria/Content"
mkdir "$W/Terraria/Content/MusicTest"
for f in xgs xsb xwb; do      # free test sounds in the format of Terraria's music
    curl -fsSL --retry 3 -o "$W/Terraria/Content/MusicTest/Tests.$f" \
        "https://raw.githubusercontent.com/MonoGame/MonoGame/07aff46878ec906b88ba14b37e97ef1f0d949e7e/Tests/Assets/Audio/Win/Tests.$f"
done
printf '%s\t%s\t%s\t%s\n' tModLoader Terraria.Social.SocialAPI Initialize mode \
    ReLogic ReLogic.Content.Sources.ContentSource GetExtension assetName \
    FNA Microsoft.Xna.Framework.Content.ContentManager OpenStream assetName > "$W/keep.txt"
RT=System.Runtime.InteropServices.RuntimeInformation
export DEVELOPER_DIR=/Library/Developer/CommandLineTools   # only what the owner's Mac will have
/usr/bin/python3 --version
OUT="$W/tModLoader.app"; GET=(--test-tml "$TML")
[ "${3:-}" = ipa ] && { OUT="$W/tModLoader-personal.ipa"; GET=(); }
if [ -n "${4:-}" ]; then      # where Steam puts the mods the owner subscribed to
    SHOP="$HOME/Library/Application Support/Steam/steamapps/workshop/content/1281930"
    for m in 2824688072:CalamityMod 2824688266:CalamityModMusic 2825583251:MoreAccessories; do
        mkdir -p "$SHOP/${m%%:*}/2026.10"; cp "$4/${m##*:}.tmod" "$SHOP/${m%%:*}/2026.10/"
    done
    GET+=(--mods)
fi
/usr/bin/python3 "$KIT/pack.py" --test-content "$W/Terraria" ${GET[@]+"${GET[@]}"} --test-library "$W/standin/standin.dll" \
    --test-keep "$W/keep.txt" --out "$OUT" \
    --test-edit "call:Terraria.Program::RunGame=TESTLIB|StandIn::Early" \
    --test-edit "call:Terraria.Main::InitTMLContentManager=TESTLIB|StandIn::Run" \
    --test-edit "call:Terraria.Main::DoDraw=TESTLIB|StandIn::Frame" \
    --test-edit "nothrow:Terraria.Mount::Initialize" \
    --test-edit "swap:Terraria.Audio.LegacyAudioSystem::.ctor@Terraria.Main::LoadContent=TESTLIB|StandIn::NoMusic" \
    --test-edit "swap:$RT::IsOSPlatform@Terraria.ModLoader.Engine.InstallVerifier::.cctor=TESTLIB|StandIn::IsOSPlatform" \
    --test-edit "swap:$RT::get_ProcessArchitecture@Terraria.ModLoader.Engine.InstallVerifier::.cctor=TESTLIB|StandIn::ProcessArchitecture"
if [ "${3:-}" = ipa ]; then
    # Unpacks to a normal app: right program, everything made for iPhones, libraries signed and complete.
    mkdir "$W/look"; /usr/bin/unzip -q "$OUT" -d "$W/look"; rm "$OUT"; mv "$W/look/Payload/tModLoader.app" "$W/tModLoader.app"
    test -x "$W/tModLoader.app/ModLoaderApp"
    plutil -lint "$W/tModLoader.app/Info.plist"
    for f in "$W/tModLoader.app/ModLoaderApp" "$W"/tModLoader.app/Frameworks/*.dylib; do
        kind=$(otool -l "$f" | awk '$1 == "platform" { print $2; exit }')
        [ "$kind" = 2 ] && [ "$(lipo -archs "$f")" = arm64 ] || { echo "not for iPhones: $f ($kind)"; exit 1; }
    done
    for f in "$W"/tModLoader.app/Frameworks/*.dylib; do codesign --verify "$f"; done
    for n in tModLoader FNA ReLogic TerrariaHost; do test -s "$W/tModLoader.app/Frameworks/lib$n.dylib"; done
    if [ -n "${4:-}" ]; then
        test -s "$W/tModLoader.app/Frameworks/libCalamityMod.dylib"
        ls -l "$W/tModLoader.app/game/Mods"; cat "$W/tModLoader.app/game/Mods/enabled.json"; echo
        du -sh "$W/tModLoader.app"; ls -l "$W/tModLoader.app/Frameworks/"*Calamity* "$W/tModLoader.app/Frameworks/"*Accessor*
    fi
    codesign -d --entitlements - "$W/tModLoader.app/ModLoaderApp" 2>&1 | grep -c "increased-memory-limit"
    echo "THE IPHONE FILE IS COMPLETE"
fi
ls "$W/tModLoader.app" "$W/tModLoader.app/game" "$W/tModLoader.app/Frameworks"
