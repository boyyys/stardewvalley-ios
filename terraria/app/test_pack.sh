#!/usr/bin/env bash
# Runs pack.py on GitHub the way the owner's Mac will, but with placeholder content and the test
# library of terraria-scout/client, since there is no Terraria here. The result is deleted with
# the machine: it holds tModLoader's precompiled code.
# Usage: test_pack.sh <kit dir> <work dir>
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
printf '%s\t%s\t%s\t%s\n' tModLoader Terraria.Social.SocialAPI Initialize mode \
    ReLogic ReLogic.Content.Sources.ContentSource GetExtension assetName \
    FNA Microsoft.Xna.Framework.Content.ContentManager OpenStream assetName > "$W/keep.txt"
RT=System.Runtime.InteropServices.RuntimeInformation
export DEVELOPER_DIR=/Library/Developer/CommandLineTools   # only what the owner's Mac will have
/usr/bin/python3 --version
/usr/bin/python3 "$KIT/pack.py" --test-content "$W/Terraria" --test-tml "$TML" --test-library "$W/standin/standin.dll" \
    --test-keep "$W/keep.txt" --out "$W/tModLoader.app" \
    --test-edit "call:Terraria.Program::RunGame=TESTLIB|StandIn::Early" \
    --test-edit "call:Terraria.Main::InitTMLContentManager=TESTLIB|StandIn::Run" \
    --test-edit "call:Terraria.Main::DoDraw=TESTLIB|StandIn::Frame" \
    --test-edit "nothrow:Terraria.Mount::Initialize" \
    --test-edit "swap:Terraria.Audio.LegacyAudioSystem::.ctor@Terraria.Main::LoadContent=TESTLIB|StandIn::NoMusic" \
    --test-edit "swap:$RT::IsOSPlatform@Terraria.ModLoader.Engine.InstallVerifier::.cctor=TESTLIB|StandIn::IsOSPlatform" \
    --test-edit "swap:$RT::get_ProcessArchitecture@Terraria.ModLoader.Engine.InstallVerifier::.cctor=TESTLIB|StandIn::ProcessArchitecture"
ls "$W/tModLoader.app" "$W/tModLoader.app/game" "$W/tModLoader.app/Frameworks"
