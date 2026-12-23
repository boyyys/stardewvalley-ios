#!/usr/bin/env bash
# Builds simtest and makes tModLoader call it when its server starts (active with SIMTEST=1).
# Usage: install_simtest.sh <work dir with tmlpatch/> <tModLoader dir>
set -euo pipefail
W="$1"; TML="$2"
HERE="$(cd "$(dirname "$0")" && pwd)"
FNA=$(find "$TML/Libraries" -name FNA.dll | head -1)
DETOUR=$(find "$TML/Libraries" -name MonoMod.RuntimeDetour.dll -path '*lib*' | sort -V | tail -1)
dotnet build "$HERE/simtest/simtest.csproj" -c Release -o "$W/simtest" --nologo -v q -p:TML="$TML" -p:FNA="$FNA" -p:Detour="$DETOUR"
cp "$W/simtest/simtest.dll" "$TML/"
python3 "$HERE/add_to_deps.py" "$TML/tModLoader.deps.json" simtest
dotnet "$W/tmlpatch/tmlpatch.dll" "$TML/tModLoader.dll" "$W/tModLoader.patched.dll" \
    "call:Terraria.Netplay::StartServer=$W/simtest/simtest.dll|SimTest::Run"
mv "$W/tModLoader.patched.dll" "$TML/tModLoader.dll"
